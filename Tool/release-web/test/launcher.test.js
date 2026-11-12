import assert from 'node:assert/strict';
import { test } from 'node:test';
import { mkdtemp, mkdir, rm, writeFile } from 'node:fs/promises';
import { randomBytes } from 'node:crypto';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import zlib from 'node:zlib';
import { createZip, dosDateTime, listZip } from '../lib/zip.js';
import {
  buildLauncherManifest,
  expansionLimit,
  inspectLauncherSource,
  launcherManifestKey,
  packageKey,
  validateLauncherManifest,
} from '../lib/launcher.js';
import { loadSigningKey, signManifest, verifyManifestText } from '../lib/content.js';

async function withDir(files, body) {
  const dir = await mkdtemp(join(tmpdir(), 'release-web-launcher-test-'));
  try {
    for (const [path, data] of Object.entries(files)) {
      const full = join(dir, ...path.split('/'));
      await mkdir(join(full, '..'), { recursive: true });
      await writeFile(full, data);
    }
    return await body(dir);
  } finally {
    await rm(dir, { recursive: true, force: true });
  }
}

/** 按中央目录逐个条目解出内容，验证 crc 与大小。 */
function extract(buffer) {
  const out = {};
  for (const e of listZip(buffer)) {
    const nameLength = buffer.readUInt16LE(e.offset + 26);
    const extraLength = buffer.readUInt16LE(e.offset + 28);
    const start = e.offset + 30 + nameLength + extraLength;
    const raw = buffer.subarray(start, start + e.compressedSize);
    const data = e.method === 8 ? zlib.inflateRawSync(raw) : Buffer.from(raw);
    assert.equal(data.length, e.size, e.name);
    assert.equal(zlib.crc32(data), e.crc, e.name);
    out[e.name] = data;
  }
  return out;
}

test('zip 往返：压缩与存储条目、UTF-8 文件名、子目录', async () => {
  const files = {
    'Dfo.Launcher.exe': Buffer.from('MZ'.repeat(5000)),
    'random.bin': randomBytes(4096), // 压不小，应存储
    'wwwroot/css/app.css': Buffer.from('body{}\n'.repeat(100)),
    '日本語/ファイル.txt': Buffer.from('内容'),
    'empty.txt': Buffer.alloc(0),
  };
  await withDir(files, async (dir) => {
    const list = Object.keys(files).sort().map((path) => ({ path, fullPath: join(dir, ...path.split('/')) }));
    let seen = 0;
    const zip = await createZip(list, { onFile: () => seen++ });
    assert.equal(seen, list.length);
    const entries = listZip(zip);
    assert.deepEqual(entries.map((e) => e.name), list.map((f) => f.path));
    assert.equal(entries.find((e) => e.name === 'random.bin').method, 0);
    assert.equal(entries.find((e) => e.name === 'Dfo.Launcher.exe').method, 8);
    const out = extract(zip);
    for (const [path, data] of Object.entries(files)) assert.deepEqual(out[path], data, path);
  });
});

test('DOS 日期时间', () => {
  assert.deepEqual(dosDateTime(new Date(2026, 10, 12, 17, 45, 31)), { time: (17 << 11) | (45 << 5) | 15, date: (46 << 9) | (11 << 5) | 12 });
  assert.equal(dosDateTime(new Date(1970, 0, 1)).time, 0);
});

test('解压上限与启动器一致', () => {
  assert.equal(expansionLimit(0), 0);
  assert.equal(expansionLimit(1000), 20_000);
  assert.equal(expansionLimit(2 ** 30), 2 * 2 ** 30);
});

test('存储桶键', () => {
  assert.equal(packageKey('1.0.0'), 'launcher/1.0.0/Dfo.Launcher-1.0.0-win-x64.zip');
  assert.equal(launcherManifestKey('1.0.0'), 'launcher/1.0.0/launcher-1.0.0.json');
});

test('启动器配置校验对应网关 ValidateLauncher', () => {
  const good = buildLauncherManifest({ version: '1.0.0', url: 'https://b.cos.ap-beijing.myqcloud.com/launcher/1.0.0/x.zip', sha256: 'a'.repeat(64), size: 10 });
  assert.deepEqual(Object.keys(good), ['version', 'url', 'sha256', 'size']);
  assert.deepEqual(validateLauncherManifest(good), []);
  assert.equal(validateLauncherManifest({ ...good, version: '01.0' }).length, 1);
  assert.equal(validateLauncherManifest({ ...good, url: 'http://example.com/x.zip' }).length, 1);
  assert.equal(validateLauncherManifest({ ...good, url: 'https://example.com/x.zip?sig=1' }).length, 1);
  assert.equal(validateLauncherManifest({ ...good, sha256: 'xyz' }).length, 1);
  assert.equal(validateLauncherManifest({ ...good, size: 0 }).length, 1);
});

test('启动器目录检查：必须有启动器程序和引导器，不跳过保留区', async () => {
  await withDir({ 'Dfo.Launcher.exe': 'a', 'DfoLauncher.exe': 'b', 'Launcher.ini.example': 'c', 'wwwroot/index.html': 'd' }, async (dir) => {
    const info = await inspectLauncherSource(dir);
    assert.equal(info.files, 4);
    assert.equal(info.errorCount, 0);
  });
  await withDir({ 'DfoLauncher.exe': 'b' }, async (dir) => {
    const info = await inspectLauncherSource(dir);
    assert.equal(info.errorCount, 1);
    assert.match(info.errors[0], /Dfo\.Launcher\.exe/);
  });
  await withDir({ 'Dfo.Launcher.exe': 'a' }, async (dir) => {
    const info = await inspectLauncherSource(dir);
    assert.equal(info.errorCount, 1);
    assert.match(info.errors[0], /DfoLauncher\.exe/);
  });
});

test('启动器配置签名可验', async () => {
  const seed = randomBytes(32).toString('base64');
  await withDir({ 'signing.key': seed }, async (dir) => {
    const key = await loadSigningKey(join(dir, 'signing.key'));
    const text = signManifest(buildLauncherManifest({ version: '1.0.0', url: 'https://b.example/launcher/1.0.0/x.zip', sha256: 'b'.repeat(64), size: 5 }), key);
    assert.ok(verifyManifestText(text, key.publicKey));
    assert.deepEqual(Object.keys(JSON.parse(text)), ['version', 'url', 'sha256', 'size', 'signature']);
  });
});
