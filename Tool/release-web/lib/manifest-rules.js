// 游戏版本文件的结构规则，逐条移植自 Launcher/Dfo.Launcher.Contracts：
//   ReleaseVersion、ProtectMatcher、ContentManifestRules。
// 网关与启动器用 C# 版校验，这里不一致就会生成被拒绝的版本文件；改规则时两边一起改。

export const CURRENT_SCHEMA = 1;
export const DEFAULT_PROTECT = ['Launcher.ini', 'launcher/**', '.dnfupdate/**', 'screenshot/**', '*.ini.user'];

// ---------- ReleaseVersion ----------

const MAX_SEGMENTS = 4;

/** 1–4 段以点分隔的非负整数，除 0 外不允许前导零；返回 4 段数组，非法时返回 null。 */
export function parseVersion(text) {
  if (typeof text !== 'string' || text.length === 0) return null;
  const parts = text.split('.');
  if (parts.length > MAX_SEGMENTS) return null;
  const values = [0, 0, 0, 0];
  for (let i = 0; i < parts.length; i++) {
    const part = parts[i];
    if (part.length === 0 || (part.length > 1 && part[0] === '0') || !/^[0-9]+$/.test(part)) return null;
    const value = Number(part);
    if (value > 2147483647) return null;
    values[i] = value;
  }
  return values;
}

export function compareVersions(a, b) {
  const x = parseVersion(a);
  const y = parseVersion(b);
  for (let i = 0; i < MAX_SEGMENTS; i++) {
    if (x[i] !== y[i]) return x[i] < y[i] ? -1 : 1;
  }
  return 0;
}

// ---------- ProtectMatcher ----------

function escapeRegexChar(c) {
  return /[\\^$.*+?()[\]{}|\-/#\s]/.test(c) ? '\\' + c : c;
}

function protectToRegex(pattern, anchored) {
  let source = anchored ? '^' : '^(?:.*/)?';
  for (let i = 0; i < pattern.length; i++) {
    const c = pattern[i];
    if (c === '*' && pattern[i + 1] === '*') {
      i++;
      if (pattern[i + 1] === '/') {
        i++;
        source += '(?:.*/)?';
      } else {
        source += '.*';
      }
    } else if (c === '*') {
      source += '[^/]*';
    } else if (c === '?') {
      source += '[^/]';
    } else {
      source += escapeRegexChar(c);
    }
  }
  return new RegExp(source + '$', 'is');
}

export class ProtectMatcher {
  constructor(patterns) {
    this.patterns = patterns;
    this.fileRegexes = [];
    this.directoryRegexes = [];
    for (const pattern of patterns) {
      if (
        typeof pattern !== 'string' ||
        pattern.trim().length === 0 ||
        pattern.includes('\\') ||
        pattern.startsWith('/') ||
        pattern.split('/').some((s) => s === '' || s === '.' || s === '..')
      ) {
        throw new Error(`protect 模式“${pattern}”非法：必须是以 / 分隔的相对路径，不能含 \\、空段、. 或 ..。`);
      }
      const anchored = pattern.includes('/');
      this.fileRegexes.push(protectToRegex(pattern, anchored));
      if (pattern.endsWith('/**')) {
        this.directoryRegexes.push(protectToRegex(pattern.slice(0, -3), anchored));
      }
    }
  }

  isProtected(relativePath) {
    return this.fileRegexes.some((r) => r.test(relativePath));
  }

  isProtectedDirectory(relativePath) {
    return this.directoryRegexes.some((r) => r.test(relativePath));
  }
}

// ---------- ContentManifestRules ----------

const INVALID_PATH_CHARS = ['\\', ':', '*', '?', '"', '<', '>', '|'];
const RESERVED_NAMES = new Set(
  [
    'CON', 'PRN', 'AUX', 'NUL',
    'COM1', 'COM2', 'COM3', 'COM4', 'COM5', 'COM6', 'COM7', 'COM8', 'COM9',
    'LPT1', 'LPT2', 'LPT3', 'LPT4', 'LPT5', 'LPT6', 'LPT7', 'LPT8', 'LPT9',
    'COM¹', 'COM²', 'COM³', 'LPT¹', 'LPT²', 'LPT³', 'CONIN$', 'CONOUT$',
  ].map((n) => n.toUpperCase()),
);
const LAUNCHER_ROOT_FILES = new Set(
  ['DfoLauncher.exe', 'Launcher.ini', 'Launcher.settings.json', 'Launcher.preferences.json'].map((n) => n.toLowerCase()),
);

/** .NET char.IsControl：U+0000–U+001F 与 U+007F–U+009F。 */
function isControl(code) {
  return code <= 0x1f || (code >= 0x7f && code <= 0x9f);
}

export function isLauncherReserved(path) {
  const first = path.split('/')[0].toLowerCase();
  return first === '.dnfupdate' || first === 'launcher' || LAUNCHER_ROOT_FILES.has(path.toLowerCase());
}

function stemOf(segment) {
  const dot = segment.indexOf('.');
  return (dot < 0 ? segment : segment.slice(0, dot)).replace(/ +$/, '');
}

function hasShortNameMarker(segment) {
  for (let i = 0; i + 1 < segment.length; i++) {
    if (segment[i] === '~' && segment[i + 1] >= '0' && segment[i + 1] <= '9') return true;
  }
  return false;
}

export function isSafeRelativePath(path) {
  if (typeof path !== 'string' || path.length === 0) return false;
  if (INVALID_PATH_CHARS.some((c) => path.includes(c))) return false;
  for (let i = 0; i < path.length; i++) {
    if (isControl(path.charCodeAt(i))) return false;
  }
  if (isLauncherReserved(path)) return false;
  for (const segment of path.split('/')) {
    if (
      segment.length === 0 ||
      segment.endsWith('.') ||
      segment.endsWith(' ') ||
      RESERVED_NAMES.has(stemOf(segment).toUpperCase()) ||
      hasShortNameMarker(segment)
    ) {
      return false;
    }
  }
  return true;
}

export function isSha256(value) {
  return typeof value === 'string' && /^[0-9a-fA-F]{64}$/.test(value);
}

const LOOPBACK_HOSTS = /^(localhost|127(\.\d{1,3}){3}|\[::1\])$/i;

/** objectBase：https 绝对地址，或主机为本机的 http；不带用户信息、查询串与片段。 */
export function isAllowedObjectBase(text) {
  let url;
  try {
    url = new URL(text);
  } catch {
    return false;
  }
  const httpsOrLoopback = url.protocol === 'https:' || (url.protocol === 'http:' && LOOPBACK_HOSTS.test(url.hostname));
  return (
    httpsOrLoopback &&
    url.hostname.length > 0 &&
    url.username === '' &&
    url.password === '' &&
    !text.includes('?') &&
    !text.includes('#')
  );
}

/** 返回全部不满足的规则；为空表示通过。对应 ContentManifestRules.Validate。 */
export function validateManifest(manifest) {
  const messages = [];
  if (manifest.schema !== CURRENT_SCHEMA) messages.push(`schema 必须为 ${CURRENT_SCHEMA}，实际为 ${manifest.schema}。`);
  if (!parseVersion(manifest.version)) messages.push(`版本号“${manifest.version}”不合法。`);
  if (!isAllowedObjectBase(manifest.objectBase)) {
    messages.push(`objectBase“${manifest.objectBase}”不合法：必须是不带查询串与用户信息的 https 绝对地址，http 只允许本机地址。`);
  }
  let protect = null;
  try {
    protect = new ProtectMatcher(manifest.protect ?? []);
  } catch (error) {
    messages.push('protect 模式不合法：' + error.message);
  }
  if (!Array.isArray(manifest.files) || manifest.files.length === 0) {
    messages.push('files 不能为空。');
    return messages;
  }
  const seen = new Set();
  manifest.files.forEach((file, i) => {
    const at = `files[${i}]`;
    if (!file) {
      messages.push(`${at} 是空元素。`);
      return;
    }
    if (typeof file.path === 'string' && isLauncherReserved(file.path)) {
      messages.push(`${at} 的路径“${file.path}”属于启动器自己的区域，版本文件不能列出。`);
    } else if (!isSafeRelativePath(file.path)) {
      messages.push(`${at} 的路径“${file.path}”越界或不合法。`);
    } else if (protect && protect.isProtected(file.path)) {
      messages.push(`${at} 的路径“${file.path}”命中 protect，内容更新不能覆盖它。`);
    } else if (seen.has(file.path.toLowerCase())) {
      messages.push(`${at} 的路径“${file.path}”与前面的条目重复（忽略大小写）。`);
    } else {
      seen.add(file.path.toLowerCase());
    }
    if (!isSha256(file.sha256)) messages.push(`${at} 的 sha256 不是 64 位十六进制。`);
    if (!(file.size >= 0)) messages.push(`${at} 的 size 为负数。`);
    if (file.zsize !== undefined && !(file.zsize > 0)) messages.push(`${at} 的 zsize 必须为空或大于 0。`);
  });
  return messages;
}

/** 对象相对 objectBase 的键：sha256 前两位 / sha256，小写。 */
export function objectKey(sha256) {
  const lower = sha256.toLowerCase();
  return lower.slice(0, 2) + '/' + lower;
}
