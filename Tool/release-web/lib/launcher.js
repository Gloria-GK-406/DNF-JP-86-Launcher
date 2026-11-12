// 启动器版本的上传、列出与删除。存储桶 launcher/ 下每个 x.y.z/ 文件夹是一个启动器版本：
//   launcher/x.y.z/Dfo.Launcher-x.y.z-win-x64.zip   安装包（由启动器发布目录打包）
//   launcher/x.y.z/launcher-x.y.z.json             已签名的启动器配置，最后写入；有它才算上传完成
// 启动器配置的格式、签名与校验对应 Dfo.ReleaseTool 的 LauncherPublisher 与网关的 ManifestRules.ValidateLauncher。

import { EventEmitter } from 'node:events';
import { createHash, randomBytes } from 'node:crypto';
import { mkdir, mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { loadSigningKey, ProtectMatcher, scanSource, signManifest, verifyManifestText } from './content.js';
import { compareVersions, isAllowedObjectBase, isSha256, parseVersion } from './manifest-rules.js';
import { gatewayCurrentVersion } from './publisher.js';
import { DATA_DIR } from './store.js';
import { createZip } from './zip.js';

export const LAUNCHER_ROOT = 'launcher/';
export const LAUNCHER_EXE = 'Dfo.Launcher.exe';
export const BOOTSTRAPPER_EXE = 'DfoLauncher.exe';
/** 与启动器 LauncherPackageExtractor 相同：解压后总大小不超过安装包的 20 倍，且不超过 2 GiB。 */
export const MAX_EXPANSION_RATIO = 20;
export const MAX_TOTAL_BYTES = 2 * 2 ** 30;

export const launcherFolder = (version) => `${LAUNCHER_ROOT}${version}/`;
export const packageFileName = (version) => `Dfo.Launcher-${version}-win-x64.zip`;
export const packageKey = (version) => launcherFolder(version) + packageFileName(version);
export const launcherManifestKey = (version) => `${launcherFolder(version)}launcher-${version}.json`;
export const localLauncherManifestPath = (bucket, version) => join(DATA_DIR, 'manifests', bucket, `launcher-${version}.json`);

export function expansionLimit(packageSize) {
  if (packageSize <= 0) return 0;
  return packageSize > MAX_TOTAL_BYTES / MAX_EXPANSION_RATIO ? MAX_TOTAL_BYTES : packageSize * MAX_EXPANSION_RATIO;
}

/** 属性顺序与 C# LauncherManifest 相同。 */
export function buildLauncherManifest({ version, url, sha256, size }) {
  return { version, url, sha256, size };
}

/** 对应网关 ManifestRules.ValidateLauncher；返回全部不满足的规则，为空表示通过。 */
export function validateLauncherManifest(manifest) {
  const messages = [];
  if (!parseVersion(manifest.version)) messages.push(`版本号“${manifest.version}”不合法。`);
  if (!isAllowedObjectBase(manifest.url)) {
    messages.push(`url“${manifest.url}”不合法：必须是不带查询串与用户信息的 https 绝对地址，http 只允许本机地址。`);
  }
  if (!isSha256(manifest.sha256)) messages.push('sha256 不是 64 位十六进制。');
  if (!(Number.isSafeInteger(manifest.size) && manifest.size > 0)) messages.push('size 必须大于 0。');
  return messages;
}

/** 列出启动器版本：launcher/ 下名字是合法版本号的文件夹，按版本号从新到旧。 */
export async function listLauncherVersions(cos) {
  const { prefixes } = await cos.list(LAUNCHER_ROOT, { delimiter: '/' });
  const versions = prefixes.map((p) => p.slice(LAUNCHER_ROOT.length).replace(/\/$/, '')).filter((v) => parseVersion(v));
  const result = [];
  for (const version of versions) {
    const { objects } = await cos.list(launcherFolder(version));
    result.push({
      version,
      complete: objects.some((o) => o.key === launcherManifestKey(version)),
      objects: objects.length,
      bytes: objects.reduce((sum, o) => sum + o.size, 0),
    });
  }
  return result.sort((a, b) => compareVersions(b.version, a.version));
}

async function scanLauncher(source) {
  return scanSource(source, new ProtectMatcher([]), { skipLauncherReserved: false });
}

/** 打包前不能发布的原因：缺启动器程序或引导器。 */
function launcherErrors(files) {
  const errors = [];
  const root = new Set(files.filter((f) => !f.path.includes('/')).map((f) => f.path.toLowerCase()));
  if (!root.has(LAUNCHER_EXE.toLowerCase())) errors.push(`目录根下没有 ${LAUNCHER_EXE}，不是启动器发布目录。`);
  if (!root.has(BOOTSTRAPPER_EXE.toLowerCase())) errors.push(`目录根下没有引导器 ${BOOTSTRAPPER_EXE}：每个启动器包都要带一份，用来更新游戏目录里的引导器。`);
  return errors;
}

/** 选好启动器目录后的快速检查：只扫描、不读文件内容。 */
export async function inspectLauncherSource(source) {
  const files = await scanLauncher(source);
  if (files.length === 0) throw new Error(`目录中没有文件：${source}`);
  const errors = launcherErrors(files);
  return { files: files.length, bytes: files.reduce((sum, f) => sum + f.size, 0), errors, errorCount: errors.length };
}

export async function deleteLauncherVersion(cos, version, { gatewayUrl, onProgress } = {}) {
  if (!parseVersion(version)) throw new Error(`版本号“${version}”不合法。`);
  const current = await gatewayCurrentVersion(gatewayUrl, 'launcher');
  if (current && compareVersions(current, version) === 0) {
    throw new Error(`网关当前正在使用启动器 ${version}，不能删除。先在网关发布新版本。`);
  }
  const { objects } = await cos.list(launcherFolder(version));
  const keys = objects.map((o) => o.key);
  const manifest = launcherManifestKey(version);
  if (keys.includes(manifest)) await cos.delete(manifest);
  const rest = keys.filter((k) => k !== manifest);
  await cos.deleteMany(rest, (n) => onProgress?.(n + 1, keys.length));
  await rm(localLauncherManifestPath(cos.bucket, version), { force: true });
  return { deleted: keys.length };
}

/** 一次启动器上传。事件与快照字段同 PublishJob，另有 kind、packageSize、packageSha256。 */
export class LauncherPublishJob extends EventEmitter {
  constructor({ cos, source, version, keyPath }) {
    super();
    this.cos = cos;
    this.source = source;
    this.version = version;
    this.keyPath = keyPath;
    this.abort = new AbortController();
    this.state = {
      id: randomBytes(6).toString('hex'),
      kind: 'launcher',
      version,
      phase: 'preparing',
      totalFiles: 0,
      doneFiles: 0,
      totalBytes: 0,
      readBytes: 0,
      uploadedBytes: 0,
      uploadedObjects: 0,
      skippedObjects: 0,
      packageSize: null,
      packageSha256: null,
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
      if (await this.cos.head(launcherManifestKey(this.version))) {
        throw new Error(`启动器 ${this.version} 已经上传完成。要重传，先删除它。`);
      }
      const url = this.cos.baseUrl() + packageKey(this.version);
      if (!isAllowedObjectBase(url)) throw new Error(`安装包地址不合法：${url}`);
      const key = await loadSigningKey(this.keyPath);
      this.#set({ publicKey: key.publicKey });

      this.#set({ phase: 'scanning' });
      const files = await scanLauncher(this.source);
      if (files.length === 0) throw new Error(`目录中没有文件：${this.source}`);
      const errors = launcherErrors(files);
      if (errors.length > 0) throw new Error(errors.join('\n'));
      const totalBytes = files.reduce((sum, f) => sum + f.size, 0);
      this.#set({ totalFiles: files.length, totalBytes });

      this.#set({ phase: 'packing' });
      const zip = await createZip(files, {
        onFile: (file, size) => {
          if (this.abort.signal.aborted) throw new Error('已取消');
          this.state.readBytes += size;
          this.#set({ doneFiles: this.state.doneFiles + 1 });
        },
      });
      if (totalBytes > expansionLimit(zip.length)) {
        throw new Error(`解压后 ${totalBytes} 字节，超过启动器允许的上限（安装包的 ${MAX_EXPANSION_RATIO} 倍且不超过 2 GiB），启动器会拒绝这个包。`);
      }
      const sha256 = createHash('sha256').update(zip).digest('hex');
      this.#set({ packageSize: zip.length, packageSha256: sha256 });
      tempDir = await mkdtemp(join(tmpdir(), 'dfo-release-web-launcher-'));
      const zipPath = join(tempDir, packageFileName(this.version));
      await writeFile(zipPath, zip);

      this.#set({ phase: 'uploading', current: [packageFileName(this.version)] });
      let sent = 0;
      await this.cos.putFile(packageKey(this.version), zipPath, zip.length, {
        signal: this.abort.signal,
        contentType: 'application/zip',
        onProgress: (n) => {
          sent += n;
          this.state.uploadedBytes += n;
          this.emit('progress');
        },
        onRetry: (attempt, error) => {
          this.state.uploadedBytes -= sent;
          sent = 0;
          this.log(`重试第 ${attempt - 1} 次：${packageFileName(this.version)}（${error.message}）`);
        },
      });
      this.#set({ uploadedObjects: 1, current: [] });

      this.#set({ phase: 'signing' });
      const manifest = buildLauncherManifest({ version: this.version, url, sha256, size: zip.length });
      const invalid = validateLauncherManifest(manifest);
      if (invalid.length > 0) throw new Error('启动器配置不符合网关规则，已停止：\n' + invalid.map((e) => '  - ' + e).join('\n'));
      const text = signManifest(manifest, key);
      if (!verifyManifestText(text, key.publicKey)) throw new Error('签名自检失败，未写入启动器配置。');
      const localPath = localLauncherManifestPath(this.cos.bucket, this.version);
      await mkdir(join(localPath, '..'), { recursive: true });
      await writeFile(localPath, text, 'utf8');
      await this.cos.putText(launcherManifestKey(this.version), text);
      this.log(`启动器配置已写入 ${launcherManifestKey(this.version)}，本机副本：${localPath}`);
      this.log(`安装包：${url}（${zip.length} 字节，sha256 ${sha256}）`);
      this.#set({ phase: 'done', finishedAt: Date.now() });
    } catch (error) {
      const cancelled = this.abort.signal.aborted;
      this.#set({ phase: cancelled ? 'cancelled' : 'failed', error: cancelled ? '已取消' : error.message, finishedAt: Date.now(), current: [] });
    } finally {
      if (tempDir) await rm(tempDir, { recursive: true, force: true }).catch(() => {});
      this.emit('end');
    }
  }
}
