#!/usr/bin/env node
// 发布工具（游戏内容与启动器）的本机服务。只监听 127.0.0.1；启动时生成一次性令牌，放在打开的页面地址里（?token=），
// 接口只接受带令牌、Host 是本机地址的请求，防止其他网页借浏览器调用它（含 DNS 重绑定）。
// 页面通过 /api/events 长连接接收进度；所有页面断开 10 秒后自动退出。上传进行中不退出，传完再退。
//
// 用法：node server.js [--port 0] [--no-open]

import { randomBytes, timingSafeEqual } from 'node:crypto';
import { spawn } from 'node:child_process';
import { readFile } from 'node:fs/promises';
import http from 'node:http';
import { dirname, extname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { CosClient, CosError } from './lib/cos.js';
import { deleteVersion, inspectSource, listVersions, localManifestPath, manifestKey, PublishJob, defaultObjectBase } from './lib/publisher.js';
import { loadSigningKey } from './lib/content.js';
import {
  deleteLauncherVersion,
  inspectLauncherSource,
  LauncherPublishJob,
  launcherManifestKey,
  listLauncherVersions,
  localLauncherManifestPath,
} from './lib/launcher.js';
import { pick } from './lib/dialogs.js';
import * as store from './lib/store.js';

// 启动脚本只做 ASCII 输出（cmd 解析含中文的批处理不可靠），版本检查与中文提示放在这里。
const [nodeMajor, nodeMinor] = process.versions.node.split('.').map(Number);
if (nodeMajor < 22 || (nodeMajor === 22 && nodeMinor < 15)) {
  console.error(`Node.js 版本过低（当前 ${process.versions.node}），需要 22.15 或更高版本。`);
  process.exit(1);
}

const ROOT = dirname(fileURLToPath(import.meta.url));
const PUBLIC = join(ROOT, 'public');
const IDLE_EXIT_MS = 10_000;

const args = process.argv.slice(2);
const portArg = args.includes('--port') ? Number(args[args.indexOf('--port') + 1]) : 0;
const openBrowser = !args.includes('--no-open');
const token = randomBytes(24).toString('hex');

let cos = null; // 当前连接
let job = null; // 当前或最近一次上传任务
let busy = null; // 正在进行的删除，{ version, done, total }
const clients = new Set();
let idleTimer = null;
let port = 0;

// ---------- 推送 ----------

function broadcast(event, data) {
  const payload = `event: ${event}\ndata: ${JSON.stringify(data)}\n\n`;
  for (const res of clients) res.write(payload);
}

let progressTimer = null;
function scheduleProgress() {
  if (progressTimer) return;
  progressTimer = setTimeout(() => {
    progressTimer = null;
    if (job) broadcast('job', job.snapshot());
  }, 300);
}

let lastConsole = 0;
function consoleProgress() {
  const now = Date.now();
  if (!job || now - lastConsole < 5000) return;
  lastConsole = now;
  const s = job.snapshot();
  const pct = s.totalBytes ? ((s.readBytes / s.totalBytes) * 100).toFixed(1) : '0.0';
  console.log(`[${s.version}] ${s.phase} ${s.doneFiles}/${s.totalFiles} 文件，已读 ${pct}%，已上传 ${(s.uploadedBytes / 2 ** 20).toFixed(0)} MiB`);
}

// ---------- 生命周期 ----------

let everConnected = false;

function checkIdle() {
  clearTimeout(idleTimer);
  if (clients.size > 0) return;
  // 浏览器第一次打开页面可能较慢，首次连接前多等一会儿。
  idleTimer = setTimeout(() => {
    if (clients.size > 0) return;
    if (job?.running || busy) {
      console.log('页面已关闭，等当前任务完成后退出。');
      return;
    }
    console.log(everConnected ? '页面已全部关闭，退出。' : '页面一直没有打开，退出。');
    process.exit(0);
  }, everConnected ? IDLE_EXIT_MS : 120_000);
}

// ---------- HTTP ----------

function send(res, status, body, headers = {}) {
  const text = typeof body === 'string' ? body : JSON.stringify(body);
  res.writeHead(status, {
    'content-type': typeof body === 'string' ? 'text/plain; charset=utf-8' : 'application/json; charset=utf-8',
    'cache-control': 'no-store',
    ...headers,
  });
  res.end(text);
}

async function readJson(req) {
  const chunks = [];
  let size = 0;
  for await (const chunk of req) {
    size += chunk.length;
    if (size > 1 << 20) throw Object.assign(new Error('请求体过大'), { status: 413 });
    chunks.push(chunk);
  }
  return chunks.length ? JSON.parse(Buffer.concat(chunks).toString('utf8')) : {};
}

function authorized(req, url) {
  const given = req.headers['x-release-token'] ?? url.searchParams.get('token') ?? '';
  const a = Buffer.from(String(given));
  const b = Buffer.from(token);
  return a.length === b.length && timingSafeEqual(a, b);
}

const STATIC_TYPES = { '.html': 'text/html; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.css': 'text/css; charset=utf-8' };

async function serveStatic(res, pathname) {
  const name = pathname === '/' ? 'index.html' : pathname.slice(1);
  if (!/^[a-z0-9-]+\.(html|js|css)$/.test(name)) return send(res, 404, '未找到');
  try {
    const body = await readFile(join(PUBLIC, name));
    res.writeHead(200, { 'content-type': STATIC_TYPES[extname(name)], 'cache-control': 'no-store' });
    res.end(body);
  } catch {
    send(res, 404, '未找到');
  }
}

/** 发布类别：content（游戏内容，默认）或 launcher（启动器）。 */
function kindOf(value) {
  const kind = value ?? 'content';
  if (kind !== 'content' && kind !== 'launcher') throw new Error(`未知的发布类别“${kind}”。`);
  return kind;
}

function requireConnection() {
  if (!cos) throw Object.assign(new Error('还没有连接存储桶。'), { status: 409 });
  return cos;
}

const routes = {
  'GET /api/state': async () => {
    const settings = await store.loadSettings();
    return {
      connected: Boolean(cos),
      bucket: cos?.bucket ?? settings.bucket ?? '',
      region: cos?.region ?? settings.region ?? '',
      settings,
      savedCredentials: await store.hasSavedCredentials(),
      canRemember: store.canRemember,
      job: job?.snapshot() ?? null,
    };
  },

  'POST /api/connect': async (body) => {
    let { secretId, secretKey } = body;
    const { bucket, region, remember, useSaved } = body;
    if (useSaved) ({ secretId, secretKey } = await store.loadCredentials());
    const client = new CosClient({ secretId: secretId?.trim(), secretKey: secretKey?.trim(), bucket: bucket?.trim(), region: region?.trim() });
    // 先读后写再删，确认密钥、存储桶、地域和读写权限都没问题。
    await client.list('', { delimiter: '/' });
    const probe = `.release-web-check/${randomBytes(6).toString('hex')}`;
    await client.putText(probe, 'ok', 'text/plain');
    await client.delete(probe);
    cos = client;
    await store.saveSettings({ bucket: client.bucket, region: client.region });
    if (remember && !useSaved) await store.saveCredentials({ secretId: client.secretId, secretKey: client.secretKey });
    return { bucket: client.bucket, region: client.region };
  },

  'POST /api/disconnect': async () => {
    if (job?.running) throw Object.assign(new Error('上传进行中，不能断开。'), { status: 409 });
    cos = null;
    return {};
  },

  'POST /api/forget': async () => {
    await store.forgetCredentials();
    return {};
  },

  'POST /api/settings': async (body) => {
    const allowed = ['gatewayUrl', 'keyPath', 'source', 'launcherSource'];
    return store.saveSettings(Object.fromEntries(Object.entries(body).filter(([k]) => allowed.includes(k))));
  },

  'GET /api/versions': async (query) =>
    ({ versions: await (kindOf(query.kind) === 'launcher' ? listLauncherVersions : listVersions)(requireConnection()) }),

  'POST /api/key': async (body) => ({ publicKey: (await loadSigningKey(body.keyPath)).publicKey }),

  'POST /api/pick': async (body) => {
    const titles = { folder: '选择客户端目录', 'launcher-folder': '选择启动器发布目录', key: '选择签名私钥' };
    if (!titles[body.kind]) throw new Error('未知的选择类型。');
    const dialog = body.kind === 'launcher-folder' ? 'folder' : body.kind;
    return pick(dialog, { title: titles[body.kind], initial: body.initial || undefined });
  },

  'POST /api/inspect': async (body) => {
    const source = String(body.source ?? '').trim();
    if (kindOf(body.kind) === 'launcher') {
      if (!source) throw new Error('请选择启动器发布目录。');
      return inspectLauncherSource(source);
    }
    if (!source) throw new Error('请选择客户端目录。');
    return inspectSource(source);
  },

  'POST /api/object-base': async (body) => ({ objectBase: defaultObjectBase(requireConnection(), body.version) }),

  'POST /api/publish': async (body) => {
    const client = requireConnection();
    if (job?.running) throw Object.assign(new Error('已有上传在进行。'), { status: 409 });
    if (busy) throw Object.assign(new Error('删除进行中。'), { status: 409 });
    const launcher = kindOf(body.kind) === 'launcher';
    await store.saveSettings(launcher ? { keyPath: body.keyPath, launcherSource: body.source } : { keyPath: body.keyPath, source: body.source });
    job = launcher
      ? new LauncherPublishJob({ cos: client, source: body.source, version: body.version?.trim(), keyPath: body.keyPath })
      : new PublishJob({
          cos: client,
          source: body.source,
          version: body.version?.trim(),
          keyPath: body.keyPath,
          objectBase: body.objectBase?.trim() || undefined,
        });
    job.on('progress', () => {
      scheduleProgress();
      consoleProgress();
    });
    job.on('log', (text) => {
      console.log(text);
      broadcast('log', text);
    });
    job.on('end', () => {
      const s = job.snapshot();
      console.log(`[${s.version}] ${s.phase}${s.error ? '：' + s.error : ''}`);
      broadcast('job', s);
      checkIdle();
    });
    job.run();
    return job.snapshot();
  },

  'POST /api/publish/cancel': async () => {
    job?.cancel();
    return {};
  },

  'POST /api/delete': async (body) => {
    const client = requireConnection();
    if (job?.running) throw Object.assign(new Error('上传进行中，不能删除。'), { status: 409 });
    if (busy) throw Object.assign(new Error('已有删除在进行。'), { status: 409 });
    const settings = await store.loadSettings();
    const remove = kindOf(body.kind) === 'launcher' ? deleteLauncherVersion : deleteVersion;
    busy = { version: body.version, done: 0, total: 0 };
    try {
      return await remove(client, body.version, {
        gatewayUrl: settings.gatewayUrl,
        onProgress: (done, total) => {
          busy = { version: body.version, done, total };
          broadcast('delete', busy);
        },
      });
    } finally {
      busy = null;
      checkIdle();
    }
  },
};

async function handleApi(req, res, url) {
  if (url.pathname === '/api/events') {
    res.writeHead(200, { 'content-type': 'text/event-stream; charset=utf-8', 'cache-control': 'no-store', connection: 'keep-alive' });
    res.write(`event: hello\ndata: {}\n\n`);
    if (job) res.write(`event: job\ndata: ${JSON.stringify(job.snapshot())}\n\n`);
    clients.add(res);
    everConnected = true;
    clearTimeout(idleTimer);
    const ping = setInterval(() => res.write(': ping\n\n'), 15_000);
    req.on('close', () => {
      clearInterval(ping);
      clients.delete(res);
      checkIdle();
    });
    return;
  }

  if (url.pathname.startsWith('/api/manifest/')) {
    const version = decodeURIComponent(url.pathname.slice('/api/manifest/'.length));
    const launcher = kindOf(url.searchParams.get('kind') ?? undefined) === 'launcher';
    const client = requireConnection();
    let text;
    try {
      text = await readFile((launcher ? localLauncherManifestPath : localManifestPath)(client.bucket, version), 'utf8');
    } catch {
      text = await client.getText((launcher ? launcherManifestKey : manifestKey)(version));
    }
    res.writeHead(200, {
      'content-type': 'application/json; charset=utf-8',
      'content-disposition': `attachment; filename="${launcher ? 'launcher' : 'content'}-${version}.json"`,
      'cache-control': 'no-store',
    });
    res.end(text);
    return;
  }

  const handler = routes[`${req.method} ${url.pathname}`];
  if (!handler) return send(res, 404, { error: '未找到' });
  const body = req.method === 'POST' ? await readJson(req) : Object.fromEntries(url.searchParams);
  send(res, 200, await handler(body));
}

const server = http.createServer(async (req, res) => {
  const url = new URL(req.url, 'http://127.0.0.1');
  // 只接受以本机地址访问，挡住 DNS 重绑定。
  if (req.headers.host !== `127.0.0.1:${port}`) return send(res, 421, '只允许本机访问');
  try {
    if (!url.pathname.startsWith('/api/')) return await serveStatic(res, url.pathname);
    if (!authorized(req, url)) return send(res, 401, { error: '令牌无效，请用启动脚本打开的页面。' });
    await handleApi(req, res, url);
  } catch (error) {
    const status = error.status ?? (error instanceof CosError ? 502 : 400);
    if (!res.headersSent) send(res, status, { error: error.message, code: error.code });
  }
});

server.listen(portArg, '127.0.0.1', () => {
  port = server.address().port;
  // 令牌放查询串而不是 #：经 ShellExecute 交给浏览器时，# 片段在个别环境下会被丢掉。页面读取后从地址栏去掉。
  const pageUrl = `http://127.0.0.1:${port}/?token=${token}`;
  console.log(`发布工具已启动：${pageUrl}`);
  console.log('关闭网页后本窗口会自动退出。');
  if (openBrowser) {
    const [command, commandArgs] =
      process.platform === 'win32'
        ? ['rundll32.exe', ['url.dll,FileProtocolHandler', pageUrl]]
        : process.platform === 'darwin'
          ? ['open', [pageUrl]]
          : ['xdg-open', [pageUrl]];
    spawn(command, commandArgs, { detached: true, stdio: 'ignore' })
      .on('error', () => console.log('没能自动打开浏览器，请手动打开上面的地址。'))
      .unref();
  }
  checkIdle();
});
