// 与 C# 发布工具对拍：同一个样例目录，Node 生成并签名版本文件，再交给 C# 的
// `releasetool content --base` 读取。C# 会用同一把密钥按 ManifestCanonicalizer 验签、按 ContentManifest 解析，
// 通过就说明网关和启动器也会接受。之后比较两边的文件列表（路径、大小、sha256 必须一致）。
//
// 用法：node test/crosscheck.mjs <Dfo.ReleaseTool.exe 路径>

import { execFileSync } from 'node:child_process';
import { mkdtemp, mkdir, readFile, rm, stat, writeFile } from 'node:fs/promises';
import { randomBytes } from 'node:crypto';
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
} from '../lib/content.js';
import { DEFAULT_PROTECT } from '../lib/manifest-rules.js';

const releasetool = process.argv[2];
if (!releasetool) {
  console.error('用法：node test/crosscheck.mjs <Dfo.ReleaseTool.exe 路径>');
  process.exit(2);
}

const work = await mkdtemp(join(tmpdir(), 'release-web-crosscheck-'));
const source = join(work, 'source');
const objectBase = 'http://127.0.0.1:1/objects/';
const fixture = {
  'Script.pvf': Buffer.from('PVF '.repeat(50_000)),
  'ImagePacks2/sprite_random.NPK': randomBytes(300_000),
  'ImagePacks2/sprite_copy.NPK': null, // 与上一个内容相同
  '日本語/ファイル名.txt': Buffer.from('日本語の内容\n'.repeat(1000)),
  "odd/a+b&c'd`e.txt": Buffer.from('html sensitive'),
  'odd/é ü.txt': Buffer.from('latin'),
  'empty.bin': Buffer.alloc(0),
  'Launcher.ini': Buffer.from('[Launcher]'), // 保留区，不应列出
  'launcher/app.dll': Buffer.from('x'), // 保留区
  'screenshot/1.png': Buffer.from('x'), // protect
  'sub/user.ini.user': Buffer.from('x'), // protect
};

let failed = false;
const check = (ok, text) => {
  console.log(`${ok ? '[通过]' : '[失败]'} ${text}`);
  if (!ok) failed = true;
};

try {
  for (const [path, content] of Object.entries(fixture)) {
    const full = join(source, ...path.split('/'));
    await mkdir(join(full, '..'), { recursive: true });
    await writeFile(full, content ?? fixture['ImagePacks2/sprite_random.NPK']);
  }

  execFileSync(releasetool, ['keygen', '--out', join(work, 'keys')], { stdio: 'pipe' });
  const keyPath = join(work, 'keys', 'signing.key');
  const key = await loadSigningKey(keyPath);
  const csharpPub = (await readFile(join(work, 'keys', 'signing.pub'), 'utf8')).trim();
  check(key.publicKey === csharpPub, `由私钥推出的公钥与 C# keygen 的公钥一致（${key.publicKey}）`);

  // Node 侧：1.0.0
  const files = await scanSource(source, new ProtectMatcher(DEFAULT_PROTECT));
  const entries = [];
  for (const [i, f] of files.entries()) {
    const temp = join(work, `obj-${i}.zst`);
    const { sha256, compressedSize } = await hashAndCompress(f.fullPath, temp);
    entries.push({ path: f.path, size: f.size, sha256, zsize: isWorthCompressing(f.size, compressedSize) ? compressedSize : undefined });
  }
  const manifest = buildManifest({ version: '1.0.0', createdAt: nowCreatedAt(), objectBase, protect: DEFAULT_PROTECT, files: entries });
  ensureValid(manifest);
  const text = signManifest(manifest, key);
  check(verifyManifestText(text, key.publicKey), 'Node 自检验签');
  const nodeManifestPath = join(work, 'node-content-1.0.0.json');
  await writeFile(nodeManifestPath, text, 'utf8');

  // C# 侧：以 Node 的 1.0.0 为 --base 发布 1.0.1，C# 会先验签并解析 base。
  const out = join(work, 'cdn');
  let csharpOk = true;
  try {
    execFileSync(
      releasetool,
      ['content', '--source', source, '--version', '1.0.1', '--key', keyPath, '--out', out, '--object-base', objectBase, '--base', nodeManifestPath],
      { stdio: 'pipe' },
    );
  } catch (error) {
    csharpOk = false;
    console.log(error.stdout?.toString(), error.stderr?.toString());
  }
  check(csharpOk, 'C# 用同一公钥验签并解析 Node 生成的版本文件（--base）');

  if (csharpOk) {
    const csharp = JSON.parse(await readFile(join(out, 'manifests', 'content-1.0.1.json'), 'utf8'));
    const pick = (list) => list.map((f) => `${f.path}|${f.size}|${f.sha256}`).join('\n');
    check(pick(csharp.files) === pick(manifest.files), `文件列表一致（${manifest.files.length} 个：${manifest.files.map((f) => f.path).join('、')}）`);
    const zDiff = csharp.files.filter((f, i) => f.zsize !== manifest.files[i].zsize);
    console.log(zDiff.length ? `[信息] zsize 不同的文件（压缩实现不同，各自自洽即可）：${zDiff.map((f) => f.path).join('、')}` : '[信息] zsize 也完全一致');
    // 反向：C# 生成的版本文件，Node 验签
    const csharpText = await readFile(join(out, 'manifests', 'content-1.0.1.json'), 'utf8');
    check(verifyManifestText(csharpText, key.publicKey), 'Node 验签 C# 生成的版本文件');
  }

  // 篡改后应验签失败
  const tampered = JSON.parse(text);
  tampered.files[0].size += 1;
  check(!verifyManifestText(JSON.stringify(tampered), key.publicKey), '篡改后验签失败');
} finally {
  await rm(work, { recursive: true, force: true });
}

console.log(failed ? '对拍失败' : '对拍通过');
process.exit(failed ? 1 : 0);
