import assert from 'node:assert/strict';
import { test } from 'node:test';
import { escapeString, signingBytes, stringifyCanonical } from '../lib/canonical-json.js';
import {
  DEFAULT_PROTECT,
  ProtectMatcher,
  compareVersions,
  isAllowedObjectBase,
  isLauncherReserved,
  isSafeRelativePath,
  objectKey,
  parseVersion,
  validateManifest,
} from '../lib/manifest-rules.js';
import { buildManifest, isWorthCompressing, nowCreatedAt } from '../lib/content.js';

test('转义与 .NET 默认编码器一致', () => {
  assert.equal(escapeString('2026-11-10T15:00:00+00:00'), '2026-11-10T15:00:00\\u002B00:00');
  assert.equal(escapeString(`a"b\\c`), 'a\\u0022b\\\\c');
  assert.equal(escapeString("<>&'`"), '\\u003C\\u003E\\u0026\\u0027\\u0060');
  assert.equal(escapeString('日本'), '\\u65E5\\u672C');
  assert.equal(escapeString('é'), '\\u00E9');
  assert.equal(escapeString('😀'), '\\uD83D\\uDE00');
  assert.equal(escapeString('\n\t\r\b\f\u0001\u007f'), '\\n\\t\\r\\b\\f\\u0001\\u007F');
  assert.equal(escapeString('ImagePacks2/sprite_a-b_1.NPK *?/'), 'ImagePacks2/sprite_a-b_1.NPK *?/');
});

test('紧凑输出保持属性顺序并省略 undefined', () => {
  assert.equal(stringifyCanonical({ b: 1, a: [true, null, 'x'], c: undefined }), '{"b":1,"a":[true,null,"x"]}');
  assert.throws(() => stringifyCanonical({ x: 1.5 }));
});

test('签名输入去掉顶层 signature', () => {
  const bytes = signingBytes({ schema: 1, signature: 'abc', version: '1.0.0' });
  assert.equal(bytes.toString('utf8'), '{"schema":1,"version":"1.0.0"}');
});

test('版本号规则', () => {
  assert.deepEqual(parseVersion('1.0.1'), [1, 0, 1, 0]);
  assert.deepEqual(parseVersion('0'), [0, 0, 0, 0]);
  for (const bad of ['', '1.', '.1', '01.0', '1.0.0.0.0', '1.a', '-1', '2147483648', ' 1']) {
    assert.equal(parseVersion(bad), null, bad);
  }
  assert.equal(compareVersions('1.4', '1.4.0'), 0);
  assert.equal(compareVersions('1.10.0', '1.9.9'), 1);
});

test('protect 匹配', () => {
  const m = new ProtectMatcher(DEFAULT_PROTECT);
  assert.ok(m.isProtected('Launcher.ini'));
  assert.ok(m.isProtected('launcher.INI'));
  // 不含 / 的模式匹配任意层级的文件名（与 C# ProtectMatcher 相同，有意取宽）。
  assert.ok(m.isProtected('sub/Launcher.ini'));
  assert.ok(!m.isProtected('ImagePacks2/sprite.NPK'));
  assert.ok(m.isProtected('a/b/x.ini.user'));
  assert.ok(m.isProtected('screenshot/1.png'));
  assert.ok(m.isProtectedDirectory('screenshot'));
  assert.ok(!m.isProtectedDirectory('ImagePacks2'));
  assert.throws(() => new ProtectMatcher(['/abs']));
  assert.throws(() => new ProtectMatcher(['a//b']));
  const deep = new ProtectMatcher(['data/**/cache.bin']);
  assert.ok(deep.isProtected('data/cache.bin'));
  assert.ok(deep.isProtected('data/x/y/cache.bin'));
});

test('路径规则', () => {
  assert.ok(isSafeRelativePath('ImagePacks2/sprite.NPK'));
  assert.ok(isSafeRelativePath('日本語/ファイル.txt'));
  for (const bad of ['', '/a', 'a//b', 'a/./b', 'a/../b', 'a\\b', 'C:x', 'a.', 'a ', 'CON', 'con.txt', 'x/NUL.dat', 'LAUNCH~1.INI', 'a\u0001b', 'DfoLauncher.exe', 'launcher/x']) {
    assert.equal(isSafeRelativePath(bad), false, JSON.stringify(bad));
  }
  assert.ok(isLauncherReserved('.dnfupdate/installed.json'));
  assert.ok(isLauncherReserved('Launcher.preferences.json'));
  assert.ok(!isLauncherReserved('sub/Launcher.ini'));
});

test('objectBase 规则', () => {
  assert.ok(isAllowedObjectBase('https://b-1.cos.ap-beijing.myqcloud.com/1.0.0/objects/'));
  assert.ok(isAllowedObjectBase('http://127.0.0.1:41181/objects/'));
  assert.ok(isAllowedObjectBase('http://localhost/objects/'));
  for (const bad of ['http://example.com/objects/', 'https://u:p@x/objects/', 'https://x/objects/?a=1', 'https://x/#f', 'ftp://x/', 'objects/']) {
    assert.equal(isAllowedObjectBase(bad), false, bad);
  }
});

test('对象键与压缩门槛', () => {
  assert.equal(objectKey('AB' + '0'.repeat(62)), 'ab/ab' + '0'.repeat(62));
  assert.ok(isWorthCompressing(100, 95));
  assert.ok(!isWorthCompressing(100, 96));
  assert.ok(!isWorthCompressing(0, 0));
});

test('createdAt 写法与 .NET 一致', () => {
  assert.equal(nowCreatedAt(new Date('2026-11-10T15:04:05.678Z')), '2026-11-10T15:04:05+00:00');
});

test('版本文件校验', () => {
  const ok = buildManifest({
    version: '1.0.1',
    createdAt: nowCreatedAt(),
    objectBase: 'https://b-1.cos.ap-beijing.myqcloud.com/1.0.1/objects/',
    protect: DEFAULT_PROTECT,
    files: [{ path: 'Script.pvf', size: 3, sha256: 'a'.repeat(64), zsize: undefined }],
  });
  assert.deepEqual(validateManifest(ok), []);
  assert.deepEqual(Object.keys(ok), ['schema', 'version', 'createdAt', 'objectBase', 'files', 'protect']);
  const bad = { ...ok, files: [ok.files[0], { ...ok.files[0], path: 'script.PVF' }, { path: 'Launcher.ini', size: -1, sha256: 'x' }] };
  const errors = validateManifest(bad);
  assert.equal(errors.length, 4, errors.join('\n'));
});

test('扫描：路径统一为 NFC，跳过 macOS 元数据与保留区', async () => {
  const { mkdtemp, mkdir, writeFile, rm } = await import('node:fs/promises');
  const { tmpdir } = await import('node:os');
  const { join } = await import('node:path');
  const { scanSource, ProtectMatcher } = await import('../lib/content.js');
  const root = await mkdtemp(join(tmpdir(), 'release-web-scan-'));
  try {
    const nfd = 'デスト'; // 「デスト」的分解形式
    await mkdir(join(root, 'sub'), { recursive: true });
    await writeFile(join(root, 'sub', nfd + '.txt'), 'x');
    await writeFile(join(root, '.DS_Store'), 'x');
    await writeFile(join(root, 'sub', '._a.txt'), 'x');
    await writeFile(join(root, 'Launcher.ini'), 'x');
    await writeFile(join(root, 'a.txt'), 'x');
    const files = await scanSource(root, new ProtectMatcher(DEFAULT_PROTECT));
    assert.deepEqual(files.map((f) => f.path), ['a.txt', 'sub/' + 'デスト.txt']);
    assert.ok(files[1].fullPath.endsWith(nfd + '.txt'));
  } finally {
    await rm(root, { recursive: true, force: true });
  }
});

test('解析 PowerShell 的 CLIXML 错误输出', async () => {
  const { readPowerShellError } = await import('../lib/dialogs.js');
  const stderr = '#< CLIXML\r\n<Objs Version="1.1.0.1" xmlns="http://schemas.microsoft.com/powershell/2004/04"><S S="Error">ConvertFrom-Json : 无效对象_x000D__x000A_</S><S S="Error">所在位置 &lt;1&gt;_x000D__x000A_</S></Objs>';
  assert.equal(readPowerShellError(stderr), 'ConvertFrom-Json : 无效对象\r\n所在位置 <1>');
  assert.equal(readPowerShellError('  plain error \n'), 'plain error');
});
