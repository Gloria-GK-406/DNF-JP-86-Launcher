// 扫描客户端目录、计算 sha256 与 zstd 压缩、生成并签名版本文件。
// 规则对应 Launcher/Dfo.ReleaseTool 的 SourceScanner、ObjectStore 与 ContentPublisher。

import { createHash, createPrivateKey, createPublicKey, sign as cryptoSign, verify as cryptoVerify } from 'node:crypto';
import { createReadStream, createWriteStream } from 'node:fs';
import { lstat, readdir, readFile, stat } from 'node:fs/promises';
import { join } from 'node:path';
import { pipeline } from 'node:stream/promises';
import { Transform } from 'node:stream';
import zlib from 'node:zlib';
import { signingBytes } from './canonical-json.js';
import {
  CURRENT_SCHEMA,
  ProtectMatcher,
  isLauncherReserved,
  validateManifest,
} from './manifest-rules.js';

/** zstd 级别与"至少小 5% 才存压缩版"的门槛，与 ObjectStore 相同。 */
export const COMPRESSION_LEVEL = 9;
export function isWorthCompressing(size, compressedSize) {
  return size > 0 && compressedSize * 100 <= size * 95;
}

/** macOS 自动生成的元数据文件，不属于客户端内容。 */
function isMacMetadata(name) {
  return name === '.DS_Store' || name.startsWith('._');
}

/**
 * 递归列出要发布的文件：路径以 / 分隔、按序数排序；跳过 protect 与启动器保留区；
 * 遇到符号链接或联接点就报错，不跟随。返回 [{ path, fullPath, size }]。
 * 与 C# SourceScanner 的两点差别，都是为了在 macOS 上发布时与 Windows 结果一致：
 *   - 版本文件里的路径统一为 Unicode NFC（macOS 可能给出分解形式，Windows 上会变成另一个文件名）；
 *   - 跳过 .DS_Store 与 ._* 元数据文件。
 */
export async function scanSource(root, protect, { skipLauncherReserved = true } = {}) {
  // 打包启动器目录时不跳过保留区：启动器包里本来就要带 DfoLauncher.exe（对应 C# SourceScanner 的 skipLauncherReserved）。
  const reserved = skipLauncherReserved ? isLauncherReserved : () => false;
  const info = await stat(root).catch(() => null);
  if (!info || !info.isDirectory()) throw new Error(`源目录不存在：${root}`);
  const files = [];
  async function walk(dir, prefix) {
    for (const name of await readdir(dir)) {
      if (name === '.' || name === '..' || name.includes('/')) throw new Error(`源目录中有非法路径：${join(dir, name)}`);
      if (isMacMetadata(name)) continue;
      const full = join(dir, name);
      const relative = prefix + name.normalize('NFC');
      const entry = await lstat(full);
      if (entry.isSymbolicLink()) throw new Error(`源目录中有符号链接或联接点，拒绝发布：${full}`);
      if (entry.isDirectory()) {
        if (protect.isProtectedDirectory(relative) || reserved(relative)) continue;
        await walk(full, relative + '/');
      } else if (entry.isFile()) {
        if (protect.isProtected(relative) || reserved(relative)) continue;
        files.push({ path: relative, fullPath: full, size: entry.size });
      }
    }
  }
  await walk(root, '');
  files.sort((a, b) => (a.path < b.path ? -1 : a.path > b.path ? 1 : 0));
  return files;
}

/** 读一遍文件，同时算 sha256 并把 zstd 压缩结果写到 tempPath。返回 { sha256, compressedSize }。 */
export async function hashAndCompress(fullPath, tempPath, onBytes) {
  const hash = createHash('sha256');
  const tap = new Transform({
    transform(chunk, _encoding, callback) {
      hash.update(chunk);
      onBytes?.(chunk.length);
      callback(null, chunk);
    },
  });
  const compressor = zlib.createZstdCompress({
    params: { [zlib.constants.ZSTD_c_compressionLevel]: COMPRESSION_LEVEL },
  });
  const output = createWriteStream(tempPath);
  await pipeline(createReadStream(fullPath, { highWaterMark: 1 << 20 }), tap, compressor, output);
  return { sha256: hash.digest('hex'), compressedSize: output.bytesWritten };
}

// ---------- 签名 ----------

const PKCS8_ED25519_PREFIX = Buffer.from('302e020100300506032b657004220420', 'hex');

/** 读取私钥文件（base64 的 32 字节 Ed25519 私钥，与 releasetool keygen 的 signing.key 相同）。 */
export async function loadSigningKey(keyPath) {
  let text;
  try {
    text = await readFile(keyPath, 'utf8');
  } catch (error) {
    throw new Error(`无法读取私钥文件：${keyPath}（${error.message}）`);
  }
  const seed = Buffer.from(text.trim(), 'base64');
  if (seed.length !== 32 || seed.toString('base64') !== text.trim()) {
    throw new Error(`私钥文件内容不是 32 字节 Ed25519 私钥的 base64：${keyPath}`);
  }
  const privateKey = createPrivateKey({ key: Buffer.concat([PKCS8_ED25519_PREFIX, seed]), format: 'der', type: 'pkcs8' });
  const publicDer = createPublicKey(privateKey).export({ format: 'der', type: 'spki' });
  const publicKey = publicDer.subarray(publicDer.length - 32).toString('base64');
  return { privateKey, publicKey };
}

/** 签名并返回带 signature 的缩进 JSON 文本（缩进与验签无关，验签只看规范化后的字节）。 */
export function signManifest(manifest, key) {
  const signature = cryptoSign(null, signingBytes(manifest), key.privateKey).toString('base64');
  return JSON.stringify({ ...manifest, signature }, null, 2) + '\n';
}

/** 用公钥（base64，32 字节）验签；只用于自检。 */
export function verifyManifestText(text, publicKeyBase64) {
  const document = JSON.parse(text);
  const spki = Buffer.concat([Buffer.from('302a300506032b6570032100', 'hex'), Buffer.from(publicKeyBase64, 'base64')]);
  const publicKey = createPublicKey({ key: spki, format: 'der', type: 'spki' });
  return cryptoVerify(null, signingBytes(document), publicKey, Buffer.from(document.signature ?? '', 'base64'));
}

// ---------- 版本文件 ----------

/** 去掉毫秒、以 +00:00 结尾的 UTC 时间，与 .NET 序列化 DateTimeOffset（偏移 0）的写法相同。 */
export function nowCreatedAt(date = new Date()) {
  return date.toISOString().replace(/\.\d{3}Z$/, '+00:00');
}

/** 属性顺序与 ContentManifest 相同；zsize 为 undefined 时省略。 */
export function buildManifest({ version, createdAt, objectBase, protect, files }) {
  return {
    schema: CURRENT_SCHEMA,
    version,
    createdAt,
    objectBase,
    files: files.map((f) => ({ path: f.path, size: f.size, sha256: f.sha256, zsize: f.zsize })),
    protect: [...protect],
  };
}

export function ensureValid(manifest) {
  const errors = validateManifest(manifest);
  if (errors.length > 0) {
    throw new Error('版本文件不符合网关与启动器的共用规则，已停止发布：\n' + errors.map((e) => '  - ' + e).join('\n'));
  }
}

export { ProtectMatcher };
