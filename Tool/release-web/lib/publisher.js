// 版本的上传、列出与删除。存储桶根目录下每个 x.y.z/ 文件夹是一个版本：
//   x.y.z/objects/ab/<sha256>   该版本的全部对象（全量上传，版本之间不共享）
//   x.y.z/content-x.y.z.json    已签名的版本文件，最后写入；有它才算上传完成
// 删除版本先删版本文件再删对象，中途中断时版本显示为"未完成"，不会出现"完成但缺对象"。

import { EventEmitter } from 'node:events';
import { randomBytes } from 'node:crypto';
import { mkdir, mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import {
  buildManifest,
  ensureValid,
  hashAndCompress,
  isWorthCompressing,
  loadSigningKey,
  nowCreatedAt,
  ProtectMatcher,
  scanSource,
  signManifest,
  verifyManifestText,
} from './content.js';
import { DEFAULT_PROTECT, compareVersions, isAllowedObjectBase, objectKey, parseVersion, validateManifest } from './manifest-rules.js';
import { DATA_DIR } from './store.js';

export const manifestKey = (version) => `${version}/content-${version}.json`;
export const objectsPrefix = (version) => `${version}/objects/`;
export const defaultObjectBase = (cos, version) => `${cos.baseUrl()}${objectsPrefix(version)}`;
export const localManifestPath = (bucket, version) => join(DATA_DIR, 'manifests', bucket, `content-${version}.json`);

/** 列出版本：根目录下名字是合法版本号的文件夹，按版本号从新到旧。 */
export async function listVersions(cos) {
  const { prefixes } = await cos.list('', { delimiter: '/' });
  const versions = prefixes.map((p) => p.replace(/\/$/, '')).filter((v) => parseVersion(v));
  const result = [];
  for (const version of versions) {
    const { objects } = await cos.list(version + '/');
    const manifest = objects.find((o) => o.key === manifestKey(version));
    result.push({
      version,
      complete: Boolean(manifest),
      objects: objects.filter((o) => o.key.startsWith(objectsPrefix(version))).length,
      bytes: objects.reduce((sum, o) => sum + o.size, 0),
    });
  }
  return result.sort((a, b) => compareVersions(b.version, a.version));
}

/**
 * 网关当前对外的版本号：endpoint 为 content（游戏）或 launcher（启动器）。
 * 没配网关地址时返回 undefined；网关还没有版本时返回 null；网关不可达时抛错。
 */
export async function gatewayCurrentVersion(gatewayUrl, endpoint = 'content') {
  if (!gatewayUrl) return undefined;
  const url = new URL(`api/launcher/v2/${endpoint}`, gatewayUrl.endsWith('/') ? gatewayUrl : gatewayUrl + '/');
  let res;
  try {
    res = await fetch(url, { signal: AbortSignal.timeout(10_000) });
  } catch (error) {
    const reason = error.cause?.code ?? error.cause?.errors?.[0]?.code ?? error.cause?.message ?? error.message;
    throw new Error(`连不上网关 ${url.origin}，无法确认它正在使用的版本（${reason}）。不想核对就清空网关地址。`);
  }
  if (res.status === 404) return null;
  if (!res.ok) throw new Error(`网关返回 ${res.status}，无法确认它正在使用的版本。`);
  return (await res.json()).version ?? null;
}

/**
 * 选好客户端目录后的快速检查：只扫描、不读文件内容。返回要发布的文件数、总大小，
 * 以及按共享规则不能发布的路径（有的话上传会被拒绝）。
 */
export async function inspectSource(source) {
  const files = await scanSource(source, new ProtectMatcher(DEFAULT_PROTECT));
  if (files.length === 0) throw new Error(`目录中没有可发布的文件：${source}`);
  const errors = validateManifest(
    buildManifest({
      version: '0',
      createdAt: nowCreatedAt(),
      objectBase: 'https://placeholder.invalid/objects/',
      protect: DEFAULT_PROTECT,
      files: files.map((f) => ({ ...f, sha256: '0'.repeat(64) })),
    }),
  );
  return {
    files: files.length,
    bytes: files.reduce((sum, f) => sum + f.size, 0),
    hasPvf: files.some((f) => f.path.toLowerCase() === 'script.pvf'),
    errors: errors.slice(0, 20),
    errorCount: errors.length,
  };
}

export async function deleteVersion(cos, version, { gatewayUrl, onProgress } = {}) {
  if (!parseVersion(version)) throw new Error(`版本号“${version}”不合法。`);
  const current = await gatewayCurrentVersion(gatewayUrl);
  if (current && compareVersions(current, version) === 0) {
    throw new Error(`网关当前正在使用 ${version}，不能删除。先在网关发布新版本。`);
  }
  const { objects } = await cos.list(version + '/');
  const keys = objects.map((o) => o.key);
  const manifest = manifestKey(version);
  if (keys.includes(manifest)) await cos.delete(manifest);
  const rest = keys.filter((k) => k !== manifest);
  await cos.deleteMany(rest, (n) => onProgress?.(n + 1, keys.length));
  await rm(localManifestPath(cos.bucket, version), { force: true });
  return { deleted: keys.length };
}

/**
 * 一次上传任务。事件：'progress'（无参数，读 snapshot()）、'log'（文本）、'end'。
 * 同一版本文件夹里已存在、大小相同的对象直接跳过，所以中断后重新上传同一版本就是续传。
 */
export class PublishJob extends EventEmitter {
  constructor({ cos, source, version, keyPath, objectBase, protect = DEFAULT_PROTECT, concurrency = 4 }) {
    super();
    this.cos = cos;
    this.source = source;
    this.version = version;
    this.keyPath = keyPath;
    this.objectBase = objectBase || defaultObjectBase(cos, version);
    this.protect = protect;
    this.concurrency = concurrency;
    this.abort = new AbortController();
    this.state = {
      id: randomBytes(6).toString('hex'),
      version,
      phase: 'preparing',
      totalFiles: 0,
      doneFiles: 0,
      totalBytes: 0,
      readBytes: 0,
      uploadedBytes: 0,
      uploadedObjects: 0,
      skippedObjects: 0,
      current: [],
      error: null,
      publicKey: null,
      startedAt: Date.now(),
      finishedAt: null,
    };
  }

  snapshot() {
    return { ...this.state, current: [...this.state.current] };
  }

  get running() {
    return this.state.finishedAt === null;
  }

  cancel() {
    this.abort.abort();
  }

  log(text) {
    this.emit('log', text);
  }

  #set(patch) {
    Object.assign(this.state, patch);
    this.emit('progress');
  }

  async run() {
    let tempDir;
    try {
      if (!parseVersion(this.version)) throw new Error(`版本号“${this.version}”不合法：应为 1–4 段以点分隔的非负整数，如 1.0.1。`);
      if (!isAllowedObjectBase(this.objectBase)) throw new Error(`objectBase 不合法：${this.objectBase}`);
      if (await this.cos.head(manifestKey(this.version))) {
        throw new Error(`版本 ${this.version} 已经上传完成。要重传，先删除它。`);
      }
      const key = await loadSigningKey(this.keyPath);
      this.#set({ publicKey: key.publicKey });

      this.#set({ phase: 'scanning' });
      const protect = new ProtectMatcher(this.protect);
      const files = await scanSource(this.source, protect);
      if (files.length === 0) throw new Error(`源目录中没有可发布的文件：${this.source}`);
      // 读文件之前先按共享规则检查路径：不合格就不上传任何东西。
      ensureValid(
        buildManifest({
          version: this.version,
          createdAt: nowCreatedAt(),
          objectBase: this.objectBase,
          protect: this.protect,
          files: files.map((f) => ({ ...f, sha256: '0'.repeat(64) })),
        }),
      );
      const totalBytes = files.reduce((sum, f) => sum + f.size, 0);
      this.#set({ totalFiles: files.length, totalBytes });

      const existing = new Map((await this.cos.list(objectsPrefix(this.version))).objects.map((o) => [o.key, o.size]));
      if (existing.size > 0) this.log(`版本文件夹里已有 ${existing.size} 个对象，大小相同的将跳过（续传）。`);

      tempDir = await mkdtemp(join(tmpdir(), 'dfo-release-web-'));
      this.#set({ phase: 'uploading' });
      const results = new Array(files.length);
      const inflight = new Map();
      let next = 0;
      const worker = async () => {
        while (next < files.length) {
          if (this.abort.signal.aborted) throw new Error('已取消');
          const index = next++;
          results[index] = await this.#processFile(files[index], tempDir, existing, inflight, index);
          this.#set({ doneFiles: this.state.doneFiles + 1 });
        }
      };
      await Promise.all(Array.from({ length: this.concurrency }, worker));

      this.#set({ phase: 'signing', current: [] });
      const manifest = buildManifest({
        version: this.version,
        createdAt: nowCreatedAt(),
        objectBase: this.objectBase,
        protect: this.protect,
        files: results,
      });
      ensureValid(manifest);
      const text = signManifest(manifest, key);
      if (!verifyManifestText(text, key.publicKey)) throw new Error('签名自检失败，未写入版本文件。');
      const localPath = localManifestPath(this.cos.bucket, this.version);
      await mkdir(join(localPath, '..'), { recursive: true });
      await writeFile(localPath, text, 'utf8');
      await this.cos.putText(manifestKey(this.version), text);
      this.log(`版本文件已写入 ${manifestKey(this.version)}，本机副本：${localPath}`);
      this.#set({ phase: 'done', finishedAt: Date.now() });
    } catch (error) {
      const cancelled = this.abort.signal.aborted;
      this.#set({ phase: cancelled ? 'cancelled' : 'failed', error: cancelled ? '已取消' : error.message, finishedAt: Date.now() });
    } finally {
      if (tempDir) await rm(tempDir, { recursive: true, force: true }).catch(() => {});
      this.emit('end');
    }
  }

  async #processFile(file, tempDir, existing, inflight, index) {
    const signal = this.abort.signal;
    const temp = join(tempDir, `${index}.zst`);
    this.state.current.push(file.path);
    this.emit('progress');
    try {
      let read = 0;
      const { sha256, compressedSize } = await hashAndCompress(file.fullPath, temp, (n) => {
        read += n;
        this.state.readBytes += n;
      });
      if (read !== file.size) throw new Error(`文件在读取期间被修改：${file.path}`);
      const compressed = isWorthCompressing(file.size, compressedSize);
      const uploadPath = compressed ? temp : file.fullPath;
      const uploadLength = compressed ? compressedSize : file.size;
      const key = objectsPrefix(this.version) + objectKey(sha256);

      if (existing.get(key) === uploadLength) {
        this.state.skippedObjects++;
      } else if (inflight.has(key)) {
        await inflight.get(key);
      } else {
        let sent = 0;
        const upload = this.cos.putFile(key, uploadPath, uploadLength, {
          signal,
          onProgress: (n) => {
            sent += n;
            this.state.uploadedBytes += n;
            this.emit('progress');
          },
          onRetry: (attempt, error) => {
            this.state.uploadedBytes -= sent;
            sent = 0;
            this.log(`重试第 ${attempt - 1} 次：${file.path}（${error.message}）`);
          },
        });
        inflight.set(key, upload);
        await upload;
        existing.set(key, uploadLength);
        this.state.uploadedObjects++;
      }
      return { path: file.path, size: file.size, sha256, zsize: compressed ? compressedSize : undefined };
    } finally {
      await rm(temp, { force: true }).catch(() => {});
      this.state.current = this.state.current.filter((p) => p !== file.path);
    }
  }
}
