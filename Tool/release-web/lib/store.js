// 本机设置与凭证。
//   目录：Windows %LOCALAPPDATA%\DfoReleaseWeb；macOS ~/Library/Application Support/DfoReleaseWeb；其他 ~/.config/DfoReleaseWeb
//   settings.json   存储桶、地域、私钥路径、上次的客户端目录与网关地址（不含密钥）。
//   记住的密钥      Windows 用 DPAPI（当前用户）加密成 credentials.dpapi，经 PowerShell 调用，数据走标准输入；
//                   macOS 存进登录钥匙串（服务名 DfoReleaseWeb）；其他平台不支持记住。

import { execFile, spawn } from 'node:child_process';
import { mkdir, readFile, rm, writeFile } from 'node:fs/promises';
import { homedir } from 'node:os';
import { join } from 'node:path';

const platform = process.platform;

export const DATA_DIR =
  platform === 'win32'
    ? join(process.env.LOCALAPPDATA ?? join(homedir(), 'AppData', 'Local'), 'DfoReleaseWeb')
    : platform === 'darwin'
      ? join(homedir(), 'Library', 'Application Support', 'DfoReleaseWeb')
      : join(process.env.XDG_CONFIG_HOME ?? join(homedir(), '.config'), 'DfoReleaseWeb');

const SETTINGS = join(DATA_DIR, 'settings.json');
const DPAPI_FILE = join(DATA_DIR, 'credentials.dpapi');
const KEYCHAIN_SERVICE = 'DfoReleaseWeb';
const KEYCHAIN_ACCOUNT = 'cos';

/** 当前平台能否记住密钥。 */
export const canRemember = platform === 'win32' || platform === 'darwin';

export async function loadSettings() {
  try {
    return JSON.parse(await readFile(SETTINGS, 'utf8'));
  } catch {
    return {};
  }
}

export async function saveSettings(patch) {
  const next = { ...(await loadSettings()), ...patch };
  await mkdir(DATA_DIR, { recursive: true });
  await writeFile(SETTINGS, JSON.stringify(next, null, 2), 'utf8');
  return next;
}

// ---------- Windows：DPAPI ----------

function runPowerShell(script, input) {
  return new Promise((resolve, reject) => {
    const child = spawn('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', script], { windowsHide: true });
    let stdout = '';
    let stderr = '';
    child.stdout.on('data', (d) => (stdout += d));
    child.stderr.on('data', (d) => (stderr += d));
    child.on('error', reject);
    child.on('close', (code) => (code === 0 ? resolve(stdout.trim()) : reject(new Error(`DPAPI 调用失败：${stderr.trim() || code}`))));
    child.stdin.end(input);
  });
}

const PROTECT = `$d=[Console]::In.ReadToEnd().Trim(); Add-Type -AssemblyName System.Security; ` +
  `[Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Protect([Convert]::FromBase64String($d),$null,'CurrentUser'))`;
const UNPROTECT = `$d=[Console]::In.ReadToEnd().Trim(); Add-Type -AssemblyName System.Security; ` +
  `[Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Unprotect([Convert]::FromBase64String($d),$null,'CurrentUser'))`;

// ---------- macOS：钥匙串 ----------

function security(args) {
  return new Promise((resolve, reject) => {
    execFile('/usr/bin/security', args, (error, stdout, stderr) => {
      if (error) reject(Object.assign(new Error(`钥匙串调用失败：${stderr.trim() || error.message}`), { exitCode: error.code }));
      else resolve(stdout.trim());
    });
  });
}

// ---------- 公共接口 ----------

function encode({ secretId, secretKey }) {
  return Buffer.from(JSON.stringify({ secretId, secretKey }), 'utf8').toString('base64');
}

function decode(base64) {
  return JSON.parse(Buffer.from(base64, 'base64').toString('utf8'));
}

export async function hasSavedCredentials() {
  if (platform === 'win32') {
    return readFile(DPAPI_FILE).then(() => true, () => false);
  }
  if (platform === 'darwin') {
    return security(['find-generic-password', '-s', KEYCHAIN_SERVICE, '-a', KEYCHAIN_ACCOUNT]).then(() => true, () => false);
  }
  return false;
}

export async function saveCredentials(credentials) {
  if (platform === 'win32') {
    const protectedText = await runPowerShell(PROTECT, encode(credentials));
    await mkdir(DATA_DIR, { recursive: true });
    await writeFile(DPAPI_FILE, protectedText, 'utf8');
  } else if (platform === 'darwin') {
    // security 只能从参数接收密码；本机单用户场景下可以接受，值是 base64 包装后的 JSON。
    await security(['add-generic-password', '-U', '-s', KEYCHAIN_SERVICE, '-a', KEYCHAIN_ACCOUNT, '-w', encode(credentials)]);
  } else {
    throw new Error('当前系统不支持记住密钥。');
  }
}

export async function loadCredentials() {
  if (platform === 'win32') return decode(await runPowerShell(UNPROTECT, await readFile(DPAPI_FILE, 'utf8')));
  if (platform === 'darwin') return decode(await security(['find-generic-password', '-s', KEYCHAIN_SERVICE, '-a', KEYCHAIN_ACCOUNT, '-w']));
  throw new Error('当前系统不支持记住密钥。');
}

export async function forgetCredentials() {
  if (platform === 'win32') await rm(DPAPI_FILE, { force: true });
  else if (platform === 'darwin') await security(['delete-generic-password', '-s', KEYCHAIN_SERVICE, '-a', KEYCHAIN_ACCOUNT]).catch(() => {});
}
