// 启动器包与 C# 发布工具对拍（Windows）：
//   1. 用一个真实的启动器发布目录，Node 打包 zip；
//   2. 交给 `releasetool launcher --source <zip>`：C# 用 ZipFile.OpenRead 读包，并对同一份字节算 sha256、size、签名；
//   3. Node 按同样的 url 构造启动器配置并签名。Ed25519 签名是确定性的，两边签名必须逐字节相同，
//      说明签名输入（规范化 JSON）与网关、启动器一致；
//   4. 用 .NET 的 ZipFile.ExtractToDirectory 解包，逐个文件与发布目录比对。
//
// 用法：node test/launcher-crosscheck.mjs <Dfo.ReleaseTool.exe> <启动器发布目录>

import { execFileSync } from 'node:child_process';
import { createHash, randomBytes } from 'node:crypto';
import { mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { loadSigningKey, ProtectMatcher, scanSource, signManifest, verifyManifestText } from '../lib/content.js';
import { buildLauncherManifest, inspectLauncherSource, packageFileName, validateLauncherManifest } from '../lib/launcher.js';
import { createZip } from '../lib/zip.js';

const [releasetool, source] = process.argv.slice(2);
if (!releasetool || !source) {
  console.error('用法：node test/launcher-crosscheck.mjs <Dfo.ReleaseTool.exe> <启动器发布目录>');
  process.exit(2);
}

const version = '9.8.7';
const urlBase = 'https://crosscheck.invalid';
const work = await mkdtemp(join(tmpdir(), 'release-web-launcher-crosscheck-'));
try {
  const info = await inspectLauncherSource(source);
  if (info.errorCount) throw new Error(info.errors.join('\n'));
  const files = await scanSource(source, new ProtectMatcher([]), { skipLauncherReserved: false });
  const zip = await createZip(files);
  const zipPath = join(work, 'node.zip');
  await writeFile(zipPath, zip);
  const keyPath = join(work, 'signing.key');
  await writeFile(keyPath, randomBytes(32).toString('base64'));
  const key = await loadSigningKey(keyPath);

  const out = join(work, 'out');
  execFileSync(releasetool, ['launcher', '--source', zipPath, '--version', version, '--key', keyPath, '--out', out, '--url-base', urlBase], { stdio: 'pipe' });
  const csharp = JSON.parse(await readFile(join(out, 'manifests', `launcher-${version}.json`), 'utf8'));

  const sha256 = createHash('sha256').update(zip).digest('hex');
  const node = buildLauncherManifest({ version, url: `${urlBase}/launcher/${packageFileName(version)}`, sha256, size: zip.length });
  const errors = validateLauncherManifest(node);
  if (errors.length) throw new Error(errors.join('\n'));
  const text = signManifest(node, key);
  const signed = JSON.parse(text);
  for (const field of ['version', 'url', 'sha256', 'size', 'signature']) {
    if (signed[field] !== csharp[field]) throw new Error(`${field} 不一致：Node ${signed[field]}，C# ${csharp[field]}`);
  }
  if (!verifyManifestText(JSON.stringify(csharp), key.publicKey)) throw new Error('C# 的启动器配置用 Node 验签失败');

  const extracted = join(work, 'extracted');
  execFileSync('powershell.exe', [
    '-NoProfile',
    '-Command',
    `Add-Type -AssemblyName System.IO.Compression.FileSystem; [IO.Compression.ZipFile]::ExtractToDirectory('${zipPath.replace(/'/g, "''")}', '${extracted.replace(/'/g, "''")}')`,
  ]);
  const unpacked = await scanSource(extracted, new ProtectMatcher([]), { skipLauncherReserved: false });
  if (unpacked.length !== files.length) throw new Error(`解出 ${unpacked.length} 个文件，应为 ${files.length}`);
  for (let i = 0; i < files.length; i++) {
    if (unpacked[i].path !== files[i].path) throw new Error(`路径不一致：${unpacked[i].path} / ${files[i].path}`);
    const [a, b] = await Promise.all([readFile(unpacked[i].fullPath), readFile(files[i].fullPath)]);
    if (!a.equals(b)) throw new Error(`内容不一致：${files[i].path}`);
  }
  console.log(`通过：${files.length} 个文件，安装包 ${zip.length} 字节，sha256、size、签名与 C# 一致，.NET 解包逐文件相同。`);
} finally {
  await rm(work, { recursive: true, force: true });
}
