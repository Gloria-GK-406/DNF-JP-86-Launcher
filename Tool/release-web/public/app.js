// 发布工具页面。令牌来自启动脚本打开的地址 ?token=…，读取后从地址栏去掉。

const token = new URLSearchParams(location.search).get('token') ?? sessionStorage.getItem('release-token') ?? '';
if (token) {
  sessionStorage.setItem('release-token', token);
  history.replaceState(null, '', location.pathname);
}

const $ = (id) => document.getElementById(id);
const show = (el, visible) => (el.hidden = !visible);

async function api(method, path, body) {
  const res = await fetch(path, {
    method,
    headers: { 'x-release-token': token, ...(body ? { 'content-type': 'application/json' } : {}) },
    body: body ? JSON.stringify(body) : undefined,
  });
  const data = await res.json().catch(() => ({}));
  if (!res.ok) throw new Error(data.error ?? `请求失败（${res.status}）`);
  return data;
}

function setText(el, text) {
  el.textContent = text ?? '';
  show(el, Boolean(text));
}

const setError = (el, error) => setText(el, error ? (error.message ?? String(error)) : '');

function formatBytes(n) {
  if (n < 1024) return `${n} B`;
  const units = ['KiB', 'MiB', 'GiB', 'TiB'];
  let v = n;
  let i = -1;
  do {
    v /= 1024;
    i++;
  } while (v >= 1024 && i < units.length - 1);
  return `${v.toFixed(v < 10 ? 2 : 1)} ${units[i]}`;
}

function formatDuration(ms) {
  const s = Math.floor(ms / 1000);
  const h = Math.floor(s / 3600);
  const m = Math.floor((s % 3600) / 60);
  return h ? `${h}:${String(m).padStart(2, '0')}:${String(s % 60).padStart(2, '0')}` : `${m}:${String(s % 60).padStart(2, '0')}`;
}

// 与 lib/manifest-rules.js 的 parseVersion 相同：1–4 段，非负整数，除 0 外不带前导零。
function parseVersion(text) {
  if (!/^(0|[1-9]\d{0,9})(\.(0|[1-9]\d{0,9})){0,3}$/.test(text)) return null;
  const parts = text.split('.').map(Number);
  if (parts.some((p) => p > 2147483647)) return null;
  while (parts.length < 4) parts.push(0);
  return parts;
}

function compareVersions(a, b) {
  const x = parseVersion(a);
  const y = parseVersion(b);
  for (let i = 0; i < 4; i++) if (x[i] !== y[i]) return x[i] < y[i] ? -1 : 1;
  return 0;
}

/** 最新版本的最后一段加 1，作为默认的新版本号。 */
function suggestNext(latest) {
  if (!latest) return '1.0.0';
  const parts = latest.split('.').map(Number);
  parts[parts.length - 1]++;
  return parts.join('.');
}

// ---------- 状态 ----------

let versions = [];
let settings = {};
let kind = 'content'; // 当前分类：content（游戏内容）或 launcher（启动器）
let jobRunning = false;
let deleting = null;

const formConnect = $('form-connect');

async function refreshState() {
  const state = await api('GET', '/api/state');
  settings = state.settings ?? {};
  show($('view-connect'), !state.connected);
  show($('view-main'), state.connected);
  show($('conn-info'), state.connected);
  show($('saved-box'), state.savedCredentials);
  show(formConnect.remember.closest('label'), state.canRemember);
  formConnect.bucket.value ||= state.bucket;
  formConnect.region.value ||= state.region;
  if (state.connected) {
    $('conn-label').textContent = `${state.bucket} · ${state.region}`;
    await loadVersions();
  }
  if (state.job) renderJob(state.job);
}

// ---------- 连接 ----------

async function connect(payload) {
  const button = formConnect.querySelector('button[type=submit]');
  button.disabled = true;
  setError($('connect-error'), null);
  try {
    await api('POST', '/api/connect', payload);
    formConnect.secretKey.value = '';
    await refreshState();
  } catch (error) {
    setError($('connect-error'), error);
  } finally {
    button.disabled = false;
  }
}

formConnect.addEventListener('submit', (e) => {
  e.preventDefault();
  const f = formConnect;
  connect({ secretId: f.secretId.value, secretKey: f.secretKey.value, bucket: f.bucket.value, region: f.region.value, remember: f.remember.checked });
});

$('btn-use-saved').addEventListener('click', () => {
  if (!formConnect.bucket.reportValidity() || !formConnect.region.reportValidity()) return;
  connect({ useSaved: true, bucket: formConnect.bucket.value, region: formConnect.region.value });
});

$('btn-forget').addEventListener('click', async () => {
  await api('POST', '/api/forget');
  await refreshState();
});

$('btn-disconnect').addEventListener('click', async () => {
  try {
    await api('POST', '/api/disconnect');
    await refreshState();
  } catch (error) {
    alert(error.message);
  }
});

// ---------- 设置 ----------

const settingsDialog = $('settings');
const settingsForm = $('settings-form');

$('btn-settings').addEventListener('click', () => {
  settingsForm.gatewayUrl.value = settings.gatewayUrl ?? '';
  settingsDialog.showModal();
});
$('btn-settings-cancel').addEventListener('click', () => settingsDialog.close());
settingsForm.addEventListener('submit', async (e) => {
  e.preventDefault();
  settings = await api('POST', '/api/settings', { gatewayUrl: settingsForm.gatewayUrl.value.trim() });
  settingsDialog.close();
});

// ---------- 版本列表 ----------

async function loadVersions() {
  setError($('versions-error'), null);
  try {
    const listed = kind;
    const result = (await api('GET', `/api/versions?kind=${listed}`)).versions;
    if (listed !== kind) return;
    versions = result;
    $('versions').replaceChildren(...versions.map(renderVersionRow));
    show($('versions-empty'), versions.length === 0);
  } catch (error) {
    setError($('versions-error'), error);
  }
}

function renderVersionRow(v) {
  const tr = document.createElement('tr');
  const status = v.complete ? '<span class="tag ok">已完成</span>' : '<span class="tag warn">未完成</span>';
  tr.innerHTML = `<td class="mono"></td><td>${status}</td><td class="num">${v.objects}</td><td class="num">${formatBytes(v.bytes)}</td><td class="actions"></td>`;
  tr.cells[0].textContent = v.version;
  const actions = tr.cells[4];
  if (v.complete) {
    const a = document.createElement('a');
    a.href = `/api/manifest/${encodeURIComponent(v.version)}?kind=${kind}&token=${token}`;
    a.textContent = kind === 'launcher' ? '下载启动器配置' : '下载版本文件';
    a.className = 'link';
    actions.append(a);
  } else {
    const resume = document.createElement('button');
    resume.textContent = '续传';
    resume.className = 'link';
    resume.disabled = jobRunning || deleting !== null;
    resume.addEventListener('click', () => openWizard(v.version));
    actions.append(resume);
  }
  const del = document.createElement('button');
  del.textContent = deleting === v.version ? '删除中…' : '删除';
  del.className = 'link danger';
  del.disabled = jobRunning || deleting !== null;
  del.addEventListener('click', () => removeVersion(v.version));
  actions.append(del);
  return tr;
}

async function removeVersion(version) {
  if (!confirm(`删除${kind === 'launcher' ? '启动器' : '版本'} ${version} 的全部文件？`)) return;
  deleting = version;
  await loadVersions();
  try {
    await api('POST', '/api/delete', { kind, version });
  } catch (error) {
    alert(error.message);
  } finally {
    deleting = null;
    await loadVersions();
  }
}

$('btn-refresh').addEventListener('click', loadVersions);

for (const tab of document.querySelectorAll('.tabs [data-kind]')) {
  tab.addEventListener('click', () => {
    if (kind === tab.dataset.kind) return;
    kind = tab.dataset.kind;
    for (const t of document.querySelectorAll('.tabs [data-kind]')) t.setAttribute('aria-selected', String(t === tab));
    versions = [];
    $('versions').replaceChildren();
    loadVersions();
  });
}
$('btn-add').addEventListener('click', () => openWizard());

// ---------- 添加新版本：三步向导 ----------

const wizard = $('wizard');
const wf = $('wizard-form');
let step = 1;
let sourceInfo = null; // { path, files, bytes, ... } 检查通过的目录
let keyInfo = null; // { path, publicKey }
let presetVersion = null;

function latestVersion() {
  const list = versions.filter((v) => v.complete).map((v) => v.version);
  return list.sort(compareVersions).at(-1) ?? null;
}

function openWizard(resumeVersion) {
  presetVersion = resumeVersion ?? null;
  step = 1;
  sourceInfo = null;
  keyInfo = null;
  $('step-source').textContent = kind === 'launcher' ? '启动器目录' : '客户端目录';
  wf.source.value = (kind === 'launcher' ? settings.launcherSource : settings.source) ?? '';
  wf.version.value = presetVersion ?? suggestNext(latestVersion());
  wf.keyPath.value = settings.keyPath ?? '';
  for (const id of ['source-summary', 'source-error', 'version-note', 'version-error', 'key-summary', 'key-error', 'wizard-error']) setText($(id), '');
  renderStep();
  wizard.showModal();
  if (wf.source.value) inspectSource();
  if (wf.keyPath.value) checkKey();
}

function renderStep() {
  for (const li of wizard.querySelectorAll('.steps li')) {
    const n = Number(li.dataset.step);
    li.classList.toggle('current', n === step);
    li.classList.toggle('done', n < step);
  }
  for (const section of wizard.querySelectorAll('section[data-step]')) show(section, Number(section.dataset.step) === step);
  show($('btn-back'), step > 1);
  show($('btn-next'), step < 3);
  show($('btn-upload'), step === 3);
  $('btn-next').disabled = !canAdvance();
  $('btn-upload').disabled = !(keyInfo && sourceInfo && versionState().ok);
  if (step === 2) {
    const latest = latestVersion();
    $('version-latest').textContent = latest ? `当前最新：${latest}` : '';
    checkVersion();
  }
  if (step === 3) renderReview();
}

function canAdvance() {
  if (step === 1) return Boolean(sourceInfo);
  if (step === 2) return versionState().ok;
  return false;
}

async function pickPath(kind, input) {
  setError($('wizard-error'), null);
  try {
    const result = await api('POST', '/api/pick', { kind, initial: input.value.trim() });
    if (result.unsupported) {
      input.focus();
      return false;
    }
    if (result.path) {
      input.value = result.path;
      return true;
    }
  } catch (error) {
    setError($('wizard-error'), error);
  }
  return false;
}

// 第 1 步：目录
let inspectSeq = 0;
async function inspectSource() {
  const path = wf.source.value.trim();
  sourceInfo = null;
  setText($('source-summary'), '');
  setError($('source-error'), null);
  renderStep();
  if (!path) return;
  const seq = ++inspectSeq;
  setText($('source-summary'), '正在检查目录…');
  try {
    const info = await api('POST', '/api/inspect', { kind, source: path });
    if (seq !== inspectSeq) return;
    if (info.errorCount > 0) {
      setText($('source-summary'), '');
      setError($('source-error'), `有 ${info.errorCount} 个文件不能发布：\n` + info.errors.join('\n'));
      return;
    }
    sourceInfo = { path, ...info };
    const pvfNote = kind === 'content' && !info.hasPvf ? ' · 没有 Script.pvf' : '';
    setText($('source-summary'), `${info.files.toLocaleString()} 个文件 · ${formatBytes(info.bytes)}${pvfNote}`);
  } catch (error) {
    if (seq !== inspectSeq) return;
    setText($('source-summary'), '');
    setError($('source-error'), error);
  }
  renderStep();
}

$('btn-pick-folder').addEventListener('click', async () => {
  if (await pickPath(kind === 'launcher' ? 'launcher-folder' : 'folder', wf.source)) inspectSource();
});
wf.source.addEventListener('change', inspectSource);

// 第 2 步：版本号
function versionState() {
  const version = wf.version.value.trim();
  if (!parseVersion(version)) return { ok: false, error: version ? '版本号应为 1–4 段以点分隔的数字，如 1.0.1' : '' };
  const existing = versions.find((v) => compareVersions(v.version, version) === 0);
  if (existing?.complete) return { ok: false, error: `版本 ${existing.version} 已存在` };
  if (existing && existing.version !== version) return { ok: false, error: `存储桶里已有写法不同的同一版本 ${existing.version}` };
  return { ok: true, resume: Boolean(existing) };
}

function checkVersion() {
  const state = versionState();
  setText($('version-error'), state.error);
  setText($('version-note'), state.ok && state.resume ? '这个版本上次没有传完，将续传' : '');
  $('btn-next').disabled = !canAdvance();
}

wf.version.addEventListener('input', checkVersion);

// 第 3 步：私钥
async function checkKey() {
  const path = wf.keyPath.value.trim();
  keyInfo = null;
  setText($('key-summary'), '');
  setError($('key-error'), null);
  if (path) {
    try {
      const { publicKey } = await api('POST', '/api/key', { keyPath: path });
      keyInfo = { path, publicKey };
      setText($('key-summary'), `公钥 ${publicKey}`);
    } catch (error) {
      setError($('key-error'), error);
    }
  }
  if (step === 3) renderStep();
}

$('btn-pick-key').addEventListener('click', async () => {
  if (await pickPath('key', wf.keyPath)) checkKey();
});
wf.keyPath.addEventListener('change', checkKey);

function renderReview() {
  const review = $('review');
  review.replaceChildren();
  const rows = [
    ['目录', sourceInfo ? sourceInfo.path : ''],
    ['内容', sourceInfo ? `${sourceInfo.files.toLocaleString()} 个文件 · ${formatBytes(sourceInfo.bytes)}` : ''],
    ['版本号', wf.version.value.trim() + (versionState().resume ? '（续传）' : '')],
  ];
  for (const [k, v] of rows) {
    review.append(Object.assign(document.createElement('dt'), { textContent: k }), Object.assign(document.createElement('dd'), { textContent: v }));
  }
}

// 导航
$('btn-next').addEventListener('click', () => {
  if (!canAdvance()) return;
  step++;
  renderStep();
  if (step === 2) wf.version.focus();
});
$('btn-back').addEventListener('click', () => {
  step--;
  renderStep();
});
$('btn-wizard-cancel').addEventListener('click', () => wizard.close());
wf.addEventListener('submit', (e) => e.preventDefault());
wf.version.addEventListener('keydown', (e) => {
  if (e.key === 'Enter') {
    e.preventDefault();
    $('btn-next').click();
  }
});

$('btn-upload').addEventListener('click', async () => {
  setError($('wizard-error'), null);
  $('btn-upload').disabled = true;
  try {
    const job = await api('POST', '/api/publish', {
      kind,
      source: sourceInfo.path,
      version: wf.version.value.trim(),
      keyPath: keyInfo.path,
    });
    settings = { ...settings, [kind === 'launcher' ? 'launcherSource' : 'source']: sourceInfo.path, keyPath: keyInfo.path };
    wizard.close();
    $('job-log').replaceChildren();
    renderJob(job);
  } catch (error) {
    setError($('wizard-error'), error);
    $('btn-upload').disabled = false;
  }
});

// ---------- 上传进度 ----------

const PHASES = {
  preparing: '准备',
  scanning: '扫描目录',
  packing: '打包',
  uploading: '上传中',
  signing: '签名',
  done: '已完成',
  failed: '失败',
  cancelled: '已取消',
};

let lastPhase = null;

function renderJob(s) {
  show($('job'), true);
  const running = s.finishedAt === null;
  $('job-title').textContent = `上传${s.kind === 'launcher' ? '启动器' : ''} ${s.version} · ${PHASES[s.phase] ?? s.phase}`;
  show($('btn-cancel'), running);
  show($('btn-job-close'), !running);
  // 启动器先打包再上传一个安装包：上传阶段按已上传字节显示进度。
  const uploadingPackage = s.kind === 'launcher' && s.phase === 'uploading' && s.packageSize;
  $('job-bar').value = uploadingPackage ? s.uploadedBytes / s.packageSize : s.totalBytes ? s.readBytes / s.totalBytes : running ? 0 : 1;
  $('job-files').textContent = `${s.doneFiles.toLocaleString()} / ${s.totalFiles.toLocaleString()}`;
  $('job-read').textContent = `${formatBytes(s.readBytes)} / ${formatBytes(s.totalBytes)}`;
  const elapsed = (s.finishedAt ?? Date.now()) - s.startedAt;
  const speed = elapsed > 0 ? s.uploadedBytes / (elapsed / 1000) : 0;
  $('job-sent').textContent = `${formatBytes(s.uploadedBytes)}（${formatBytes(speed)}/s）`;
  $('job-objects').textContent = `上传 ${s.uploadedObjects}，跳过 ${s.skippedObjects}`;
  $('job-time').textContent = formatDuration(elapsed);
  $('job-current').replaceChildren(...s.current.map((p) => Object.assign(document.createElement('li'), { textContent: p })));
  setError($('job-error'), s.error);

  const wasRunning = jobRunning;
  jobRunning = running;
  $('btn-add').disabled = running;
  if (wasRunning !== running || lastPhase !== s.phase) {
    lastPhase = s.phase;
    if (!running || s.phase === 'uploading') loadVersions();
  }
}

$('btn-cancel').addEventListener('click', async () => {
  if (confirm('取消上传？已上传的部分会保留，之后可以续传。')) await api('POST', '/api/publish/cancel');
});
$('btn-job-close').addEventListener('click', () => show($('job'), false));

// ---------- 推送 ----------

function listen() {
  const events = new EventSource(`/api/events?token=${token}`);
  events.addEventListener('job', (e) => renderJob(JSON.parse(e.data)));
  events.addEventListener('log', (e) => {
    const li = document.createElement('li');
    li.textContent = JSON.parse(e.data);
    $('job-log').append(li);
  });
}

if (!token) {
  document.body.innerHTML = '<main><p class="error">请用启动脚本打开本页面。</p></main>';
} else {
  listen();
  refreshState().catch((error) => alert(error.message));
}
