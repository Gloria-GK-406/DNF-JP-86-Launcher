// 与 .NET System.Text.Json 默认编码器逐字节一致的紧凑 JSON。
//
// 启动器与网关验签时，用 ManifestCanonicalizer 把版本文件解析成 JsonNode、去掉顶层 signature、
// 再以默认选项紧凑输出为 UTF-8，签名覆盖的就是这串字节。字符串按值重新编码，所以这里必须复刻
// JavaScriptEncoder.Default 的转义：非 ASCII、控制字符和 HTML 敏感字符 " & ' < > + ` 一律写成 \uXXXX
// （十六进制大写），反斜杠写 \\，\b \t \n \f \r 用短形式。
// 例如 createdAt 的 "+00:00" 会被 .NET 写成 "\u002B00:00"；JSON.stringify 不会，直接用它签名就验不过。

const SHORT_ESCAPES = new Map([
  [0x08, '\\b'],
  [0x09, '\\t'],
  [0x0a, '\\n'],
  [0x0c, '\\f'],
  [0x0d, '\\r'],
  [0x5c, '\\\\'],
]);

const HTML_SENSITIVE = new Set(['"', '&', "'", '<', '>', '+', '`'].map((c) => c.charCodeAt(0)));

function hex4(code) {
  return '\\u' + code.toString(16).toUpperCase().padStart(4, '0');
}

/** 按 .NET 默认编码器转义字符串（不含两侧引号）。按 UTF-16 码元处理，代理对写成两个 \uXXXX。 */
export function escapeString(value) {
  let out = '';
  for (let i = 0; i < value.length; i++) {
    const code = value.charCodeAt(i);
    const short = SHORT_ESCAPES.get(code);
    if (short !== undefined) {
      out += short;
    } else if (code < 0x20 || code >= 0x7f || HTML_SENSITIVE.has(code)) {
      out += hex4(code);
    } else {
      out += value[i];
    }
  }
  return out;
}

/**
 * 紧凑序列化。只接受版本文件里会出现的类型：对象（按插入顺序）、数组、字符串、安全整数、布尔、null。
 * 值为 undefined 的属性被省略（对应 .NET 的 WhenWritingNull）。
 */
export function stringifyCanonical(value) {
  if (value === null) return 'null';
  switch (typeof value) {
    case 'string':
      return '"' + escapeString(value) + '"';
    case 'boolean':
      return value ? 'true' : 'false';
    case 'number':
      if (!Number.isSafeInteger(value)) {
        throw new TypeError(`只支持安全整数：${value}`);
      }
      return String(value);
    case 'object':
      if (Array.isArray(value)) {
        return '[' + value.map(stringifyCanonical).join(',') + ']';
      }
      return (
        '{' +
        Object.entries(value)
          .filter(([, v]) => v !== undefined)
          .map(([k, v]) => '"' + escapeString(k) + '":' + stringifyCanonical(v))
          .join(',') +
        '}'
      );
    default:
      throw new TypeError(`不支持的 JSON 值类型：${typeof value}`);
  }
}

/** 签名输入：去掉顶层 signature 后的紧凑 UTF-8 字节。 */
export function signingBytes(document) {
  const { signature, ...rest } = document;
  return Buffer.from(stringifyCanonical(rest), 'utf8');
}
