// 腾讯云 COS XML API 的最小客户端：只实现发布工具要用的上传、HEAD、GET、列目录、批量删除。
// 请求签名按 COS 文档"请求签名"实现（q-sign-algorithm=sha1），不依赖 SDK，所以工具不需要 npm install。
// 轻量对象存储（Lighthouse 版）与标准 COS 同域名：<桶名>.cos.<地域>.myqcloud.com。

import { createHash, createHmac } from 'node:crypto';
import { createReadStream } from 'node:fs';
import https from 'node:https';

const SIGN_SECONDS = 600;
const SUBRESOURCES = new Set(['delete']);

/** RFC 3986 编码（encodeURIComponent 不编码 !'()*，COS 签名要求编码）。 */
export function encodeRfc3986(text) {
  return encodeURIComponent(text).replace(/[!'()*]/g, (c) => '%' + c.charCodeAt(0).toString(16).toUpperCase());
}

function encodeKeyPath(key) {
  return '/' + key.split('/').map(encodeRfc3986).join('/');
}

function formatPairs(pairs) {
  const entries = Object.entries(pairs)
    .map(([k, v]) => [encodeRfc3986(k).toLowerCase(), encodeRfc3986(String(v))])
    .sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0));
  return {
    list: entries.map(([k]) => k).join(';'),
    text: entries.map(([k, v]) => `${k}=${v}`).join('&'),
  };
}

/** 生成 Authorization 头。签名 host 与调用方给出的头，以及全部查询参数。 */
export function signRequest({ secretId, secretKey, method, path, query = {}, headers = {}, now = Date.now() }) {
  const start = Math.floor(now / 1000) - 60;
  const keyTime = `${start};${start + SIGN_SECONDS}`;
  const signKey = createHmac('sha1', secretKey).update(keyTime).digest('hex');
  const params = formatPairs(query);
  const heads = formatPairs(headers);
  const httpString = `${method.toLowerCase()}\n${path}\n${params.text}\n${heads.text}\n`;
  const stringToSign = `sha1\n${keyTime}\n${createHash('sha1').update(httpString).digest('hex')}\n`;
  const signature = createHmac('sha1', signKey).update(stringToSign).digest('hex');
  return (
    `q-sign-algorithm=sha1&q-ak=${secretId}&q-sign-time=${keyTime}&q-key-time=${keyTime}` +
    `&q-header-list=${heads.list}&q-url-param-list=${params.list}&q-signature=${signature}`
  );
}

export class CosError extends Error {
  constructor(status, code, message, requestId) {
    super(`COS 返回 ${status}${code ? ' ' + code : ''}${message ? '：' + message : ''}`);
    this.status = status;
    this.code = code;
    this.requestId = requestId;
  }
}

function xmlValue(xml, tag) {
  const m = new RegExp(`<${tag}>([\\s\\S]*?)</${tag}>`).exec(xml);
  return m ? decodeXml(m[1]) : undefined;
}

function decodeXml(text) {
  return text
    .replace(/&lt;/g, '<')
    .replace(/&gt;/g, '>')
    .replace(/&quot;/g, '"')
    .replace(/&apos;/g, "'")
    .replace(/&amp;/g, '&');
}

function encodeXml(text) {
  return text.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
}

const RETRYABLE = new Set(['ECONNRESET', 'ETIMEDOUT', 'EPIPE', 'ECONNREFUSED', 'EAI_AGAIN', 'ENOTFOUND', 'ESOCKETTIMEDOUT']);

export class CosClient {
  constructor({ secretId, secretKey, bucket, region }) {
    if (!secretId || !secretKey || !bucket || !region) throw new Error('SecretId、SecretKey、存储桶和地域都要填写。');
    if (!/^[a-z0-9-]+-\d+$/.test(bucket)) throw new Error('存储桶名应形如 name-1250000000（带 APPID）。');
    if (!/^[a-z0-9-]+$/.test(region)) throw new Error('地域应形如 ap-beijing。');
    this.secretId = secretId;
    this.secretKey = secretKey;
    this.bucket = bucket;
    this.region = region;
    this.host = `${bucket}.cos.${region}.myqcloud.com`;
    this.agent = new https.Agent({ keepAlive: true, maxSockets: 16 });
  }

  /** 对象的公开地址前缀（不带签名），用作 objectBase 的默认值。 */
  baseUrl() {
    return `https://${this.host}/`;
  }

  /**
   * 发一个请求。body 可以是 Buffer、字符串，或 { filePath, length }（从文件流式上传，重试时重新打开）。
   * 返回 { status, headers, text }；状态码不在 ok 列表时抛 CosError。网络错误与 5xx 重试 3 次。
   */
  async request(method, key, { query = {}, headers = {}, body, ok = [200], onProgress, onRetry, signal, attempts = 4 } = {}) {
    let lastError;
    for (let attempt = 1; attempt <= attempts; attempt++) {
      if (signal?.aborted) throw new Error('已取消');
      if (attempt > 1) onRetry?.(attempt, lastError);
      try {
        return await this.#once(method, key, { query, headers, body, ok, onProgress, signal });
      } catch (error) {
        lastError = error;
        const retryable = error instanceof CosError ? error.status >= 500 : RETRYABLE.has(error.code) || error.retryable;
        if (!retryable || attempt === attempts || signal?.aborted) throw error;
        await new Promise((r) => setTimeout(r, 1000 * 2 ** (attempt - 1)));
      }
    }
    throw lastError;
  }

  #once(method, key, { query, headers, body, ok, onProgress, signal }) {
    const path = encodeKeyPath(key);
    const allHeaders = { ...headers };
    let length = 0;
    if (Buffer.isBuffer(body) || typeof body === 'string') {
      body = Buffer.isBuffer(body) ? body : Buffer.from(body, 'utf8');
      length = body.length;
    } else if (body) {
      length = body.length;
    }
    if (body || method === 'PUT' || method === 'POST') allHeaders['content-length'] = String(length);
    allHeaders.authorization = signRequest({
      secretId: this.secretId,
      secretKey: this.secretKey,
      method,
      path: '/' + key,
      query,
      headers: { host: this.host },
    });
    // 子资源（?delete）只写名字；普通参数即使为空也要写 k=，否则 COS 返回 InvalidArgument。
    const search = Object.entries(query)
      .map(([k, v]) => (SUBRESOURCES.has(k) ? encodeRfc3986(k) : `${encodeRfc3986(k)}=${encodeRfc3986(String(v))}`))
      .join('&');

    return new Promise((resolve, reject) => {
      const req = https.request(
        {
          host: this.host,
          method,
          path: path + (search ? '?' + search : ''),
          headers: allHeaders,
          agent: this.agent,
          timeout: 120_000,
          signal,
        },
        (res) => {
          const chunks = [];
          res.on('data', (c) => chunks.push(c));
          res.on('end', () => {
            const text = Buffer.concat(chunks).toString('utf8');
            if (ok.includes(res.statusCode)) {
              resolve({ status: res.statusCode, headers: res.headers, text });
            } else {
              reject(new CosError(res.statusCode, xmlValue(text, 'Code'), xmlValue(text, 'Message'), res.headers['x-cos-request-id']));
            }
          });
          res.on('error', reject);
        },
      );
      req.on('timeout', () => {
        const error = new Error('请求超时');
        error.retryable = true;
        req.destroy(error);
      });
      req.on('error', reject);
      if (!body) {
        req.end();
      } else if (Buffer.isBuffer(body)) {
        onProgress?.(body.length);
        req.end(body);
      } else {
        const stream = createReadStream(body.filePath, { highWaterMark: 1 << 20 });
        stream.on('data', (chunk) => onProgress?.(chunk.length));
        stream.on('error', (error) => req.destroy(error));
        stream.pipe(req);
      }
    });
  }

  /** 上传本地文件到 key。onProgress 报告已发送字节的增量；重试前调用 onRetry，调用方据此清零本文件的计数。 */
  putFile(key, filePath, length, { onProgress, onRetry, signal, contentType = 'application/octet-stream' } = {}) {
    return this.request('PUT', key, {
      headers: { 'content-type': contentType },
      body: { filePath, length },
      onProgress,
      onRetry,
      signal,
    });
  }

  putText(key, text, contentType = 'application/json; charset=utf-8') {
    return this.request('PUT', key, { headers: { 'content-type': contentType }, body: Buffer.from(text, 'utf8') });
  }

  async getText(key) {
    return (await this.request('GET', key)).text;
  }

  /** 对象存在时返回 { size }，不存在时返回 null。 */
  async head(key) {
    const res = await this.request('HEAD', key, { ok: [200, 404] });
    return res.status === 404 ? null : { size: Number(res.headers['content-length']) };
  }

  async delete(key) {
    await this.request('DELETE', key, { ok: [200, 204] });
  }

  /** 列出 prefix 下的对象与（delimiter 时的）公共前缀，自动翻页。 */
  async list(prefix, { delimiter } = {}) {
    const objects = [];
    const prefixes = [];
    let marker = '';
    for (;;) {
      const query = { 'max-keys': 1000 };
      if (prefix) query.prefix = prefix;
      if (delimiter) query.delimiter = delimiter;
      if (marker) query.marker = marker;
      const { text } = await this.request('GET', '', { query });
      for (const m of text.matchAll(/<Contents>([\s\S]*?)<\/Contents>/g)) {
        objects.push({ key: xmlValue(m[1], 'Key'), size: Number(xmlValue(m[1], 'Size')) });
      }
      for (const m of text.matchAll(/<CommonPrefixes>([\s\S]*?)<\/CommonPrefixes>/g)) {
        prefixes.push(xmlValue(m[1], 'Prefix'));
      }
      if (xmlValue(text, 'IsTruncated') !== 'true') break;
      marker = xmlValue(text, 'NextMarker') ?? objects.at(-1)?.key;
      if (!marker) break;
    }
    return { objects, prefixes };
  }

  /** 批量删除（每批最多 1000 个）。有删不掉的对象时抛错并列出前几个。 */
  async deleteMany(keys, onProgress) {
    for (let i = 0; i < keys.length; i += 1000) {
      const batch = keys.slice(i, i + 1000);
      const body =
        '<Delete><Quiet>true</Quiet>' + batch.map((k) => `<Object><Key>${encodeXml(k)}</Key></Object>`).join('') + '</Delete>';
      const md5 = createHash('md5').update(body).digest('base64');
      const { text } = await this.request('POST', '', {
        query: { delete: '' },
        headers: { 'content-type': 'application/xml', 'content-md5': md5 },
        body,
      });
      const errors = [...text.matchAll(/<Error>([\s\S]*?)<\/Error>/g)].map((m) => `${xmlValue(m[1], 'Key')}：${xmlValue(m[1], 'Code')}`);
      if (errors.length > 0) throw new Error(`有 ${errors.length} 个对象删除失败：${errors.slice(0, 5).join('；')}`);
      onProgress?.(Math.min(i + batch.length, keys.length));
    }
  }
}
