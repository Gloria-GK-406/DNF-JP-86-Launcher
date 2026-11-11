// 运营后台（BD-006）：由定稿原型 Document/prototype/gateway-admin.html 移植，数据全部来自 /admin/api/*。
// 修改类请求一律发 application/json（没有内容时发 {}）；401 回到登录视图；400 的 fieldErrors 显示在字段旁，其余显示为 toast。
'use strict';
(() => {
  const $ = (s, r = document) => r.querySelector(s);
  const $$ = (s, r = document) => [...r.querySelectorAll(s)];
  const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const ICON = {
    home: '<path d="M3 11 12 4l9 7v9h-6v-6H9v6H3z"/>',
    news: '<path d="M4 5h13v14H6a2 2 0 0 1-2-2zM17 9h3v8a2 2 0 0 1-2 2M8 9h6M8 13h6"/>',
    event: '<rect x="4" y="5" width="16" height="15" rx="2"/><path d="M4 10h16M9 3v4M15 3v4"/>',
    rel: '<path d="M12 3 4 7v10l8 4 8-4V7zM4 7l8 4 8-4M12 11v10"/>',
    server: '<rect x="4" y="4" width="16" height="7" rx="1.5"/><rect x="4" y="13" width="16" height="7" rx="1.5"/><path d="M8 7.5h.01M8 16.5h.01"/>',
    audit: '<path d="M5 4h14v16H5zM9 8h6M9 12h6M9 16h3"/>',
    warn: '<path d="M12 3 2 20h20zM12 10v4M12 17h.01"/>',
  };
  const svg = k => `<svg viewBox="0 0 24 24" aria-hidden="true">${ICON[k]}</svg>`;

  /* ---------- 常量（与网关服务层一致） ---------- */
  const LIMIT = { noticeTitle: 40, noticeBody: 200, eventName: 40, eventSummary: 80 };
  const NOTICE_PUBLIC = 5;
  const MAX_MANIFEST_BYTES = 8 * 1024 * 1024;
  const POLL_MS = 10000;
  const AUDIT_PAGE_SIZE = 20;
  const NOT_INITIALIZED = '后台账号未初始化，请运行 reset-admin-password';
  const HEALTH = { healthy: ['ok', '健康'], invalid: ['crit', '无效'], unreachable: ['crit', '失联'] };
  const AUDIT = {
    'server.bind': '绑定服务端',
    'maintenance.on': '切换为维护',
    'maintenance.off': '切换为开放',
    'notice.add': '添加公告',
    'notice.delete': '删除公告',
    'event.create': '创建活动',
    'event.update': '编辑活动',
    'event.delete': '删除活动',
    'content.add': '添加游戏版本',
    'launcher.add': '添加启动器版本',
    'cos.add': '添加授权 key',
    'cos.replace': '更换授权 key',
  };

  /* ---------- 格式 ---------- */
  const pad = n => String(n).padStart(2, '0');
  const toDate = iso => (iso ? new Date(iso) : null);
  const fmtTime = iso => { const d = toDate(iso); return d ? `${pad(d.getMonth() + 1)}/${pad(d.getDate())} ${pad(d.getHours())}:${pad(d.getMinutes())}` : ''; };
  const fmtFull = iso => { const d = toDate(iso); return d ? `${d.getFullYear()}/${pad(d.getMonth() + 1)}/${pad(d.getDate())} ${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}` : ''; };
  const fmtDay = d => `${pad(d.getMonth() + 1)}/${pad(d.getDate())}`;
  const fmtBytes = n => {
    if (n === null || n === undefined) return '—';
    if (n < 1024) return `${n} B`;
    const units = ['KB', 'MB', 'GB', 'TB'];
    let v = n / 1024, i = 0;
    while (v >= 1024 && i < units.length - 1) { v /= 1024; i++; }
    return `${v.toFixed(v < 10 ? 2 : 1)} ${units[i]}`;
  };
  const ago = iso => {
    const d = toDate(iso); if (!d) return '';
    const s = Math.max(0, Math.round((Date.now() - d.getTime()) / 1000));
    return s < 60 ? `${s} 秒前` : s < 3600 ? `${Math.floor(s / 60)} 分钟前` : fmtTime(iso);
  };
  const segmenter = typeof Intl !== 'undefined' && Intl.Segmenter ? new Intl.Segmenter('zh-CN', { granularity: 'grapheme' }) : null;
  const textLen = s => (segmenter ? [...segmenter.segment(s)].length : [...s].length);
  const toLocalInput = iso => { const d = toDate(iso); return d ? `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}` : ''; };
  const fromLocalInput = v => (v ? new Date(v).toISOString() : null);
  const auditTarget = (action, target) => {
    if (action.startsWith('maintenance.')) return '';
    const m = /^#\d+ ([\s\S]*)$/.exec(target || '');
    return m ? `「${m[1]}」` : target || '';
  };
  const objectPath = sha => `${sha.slice(0, 2)}/${sha}`;
  const json = obj => esc(JSON.stringify(obj, null, 2))
    .replace(/&quot;([^&]+)&quot;:/g, '<span class="k">"$1"</span>:')
    .replace(/: &quot;([^&]*)&quot;/g, ': <span class="s">"$1"</span>');

  /* ---------- 接口 ---------- */
  class ApiError extends Error {
    constructor(status, body) {
      super(body && body.message ? body.message : `请求失败（HTTP ${status}）`);
      this.status = status;
      this.code = body ? body.code : undefined;
      this.fieldErrors = (body && body.fieldErrors) || {};
      this.body = body;
    }
  }

  async function api(method, path, body) {
    const init = { method, credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' } };
    if (method !== 'GET') {
      init.headers['Content-Type'] = 'application/json';
      init.body = JSON.stringify(body ?? {});
    }
    let res;
    try {
      res = await fetch(`/admin/api/${path}`, init);
    } catch {
      throw new ApiError(0, { code: 'network', message: '连不上网关' });
    }
    const text = res.status === 204 ? '' : await res.text();
    let data = null;
    if (text) { try { data = JSON.parse(text); } catch { data = null; } }
    if (res.ok) return data;
    const err = new ApiError(res.status, data);
    if (res.status === 401 && path !== 'session') { err.handled = true; showLogin(); }
    throw err;
  }

  // 未被调用方处理的错误：401 已切到登录视图，其余显示为 toast。
  function fail(err) {
    if (err && err.handled) return;
    toast(err && err.message ? err.message : String(err));
  }

  /* ---------- 状态 ---------- */
  const S = {
    page: 'home', flow: null, seq: 0, timer: null,
    ov: null, srv: null, data: null,
    relTab: 'content', relSel: null, rebind: false, auditPage: 1,
  };

  const PAGES = [
    ['运营', [['home', '概览', 'home'], ['notice', '公告', 'news'], ['event', '活动', 'event']]],
    ['发布', [['rel', '版本', 'rel']]],
    ['系统', [['server', '服务端', 'server'], ['audit', '操作记录', 'audit']]],
  ];
  const TITLE = Object.fromEntries(PAGES.flatMap(([g, items]) => items.map(([k, l]) => [k, [g, l]])));

  const health = () => (S.srv && S.srv.bound ? S.srv.health || null : null);
  const healthy = () => health() === 'healthy';
  const healthLabel = h => (HEALTH[h] || ['idle', '未知'])[1];
  const pvfMismatch = () => !!(S.srv && S.srv.bound && S.srv.pvf && S.srv.pvf.pvfMatch === false);

  /* ---------- 外壳 ---------- */
  function shell() {
    const ov = S.ov, srv = S.srv;
    const meta = {};
    if (ov) {
      meta.notice = `<span class="ri-meta">${ov.noticeCount}</span>`;
      meta.event = ov.activeEventCount ? `<span class="ri-meta">${ov.activeEventCount} 进行中</span>` : '';
      meta.server = ov.maintenance ? '<span class="ri-meta attn">维护中</span>'
        : srv && !srv.bound ? '<span class="ri-meta crit">未绑定</span>'
          : srv && !healthy() ? `<span class="ri-meta crit">${healthLabel(health())}</span>`
            : pvfMismatch() ? '<span class="ri-meta crit">PVF</span>' : '';
    }
    $('#nav').innerHTML = PAGES.map(([g, items]) => `<div class="rail-group"><div class="rail-label">${g}</div>${items.map(([k, l, ic]) => `<button class="rail-item" type="button" data-page="${k}" aria-current="${k === S.page ? 'page' : 'false'}">${svg(ic)}<span>${l}</span>${meta[k] || ''}</button>`).join('')}</div>`).join('');
    const [g, l] = TITLE[S.page];
    $('#crumbs').innerHTML = S.flow ? `${g} / <button type="button" data-page="${S.page}">${l}</button> / <b>${esc(S.flow.title)}</b>` : `${g} / <b>${l}</b>`;
  }

  function render() {
    shell();
    const page = P[S.page];
    $('#content').innerHTML = `<div class="page">${S.flow ? S.flow.view() : page.view()}</div>`;
    (S.flow ? S.flow.wire : page.wire)?.();
  }

  // 重新读取外壳数据与当前页数据，再渲染。期间切了页面时丢弃旧结果。
  async function refresh() {
    const seq = ++S.seq;
    const page = S.page;
    try {
      const [ov, srv, data] = await Promise.all([api('GET', 'overview'), api('GET', 'server'), P[page].load ? P[page].load() : null]);
      if (seq !== S.seq) return;
      S.ov = ov; S.srv = srv; S.data = data;
      render();
    } catch (err) {
      if (seq === S.seq) fail(err);
    }
  }

  function go(page) {
    if (!P[page]) page = 'home';
    stopPolling();
    if (page === 'audit' && S.page !== 'audit') S.auditPage = 1;
    S.page = page; S.flow = null; S.rebind = false;
    if (location.hash !== `#${page}`) history.replaceState(null, '', `#${page}`);
    $('#content').scrollTop = 0;
    return refresh();
  }

  function startFlow(flow) {
    stopPolling();
    S.flow = flow;
    render();
    $('#content').scrollTop = 0;
  }

  function stopPolling() { if (S.timer) { clearInterval(S.timer); S.timer = null; } }

  function toast(msg) {
    const t = $('#toast');
    t.textContent = msg; t.hidden = false;
    clearTimeout(toast.h); toast.h = setTimeout(() => (t.hidden = true), 3200);
  }

  const dialogOpen = () => !!$('#modal .scrim');
  function dialog({ title, body = '', ok, danger, onOk, wide, noCancel }) {
    $('#modal').innerHTML = `<div class="scrim"><div class="dialog" role="dialog" aria-modal="true" aria-labelledby="dlg-t" ${wide ? 'style="width:min(600px,100%)"' : ''}><header><h3 id="dlg-t">${title}</h3></header>${body ? `<div class="body">${body}</div>` : '<div class="body" style="padding:6px"></div>'}<footer>${noCancel ? '' : '<button class="btn" type="button" data-x>取消</button>'}<button class="btn ${danger ? 'danger solid' : 'primary'}" type="button" data-ok>${ok}</button></footer></div></div>`;
    $('#modal [data-x]')?.addEventListener('click', closeDialog);
    const okBtn = $('#modal [data-ok]');
    okBtn.addEventListener('click', async () => {
      okBtn.disabled = true;
      let result;
      try { result = onOk ? await onOk() : undefined; } catch (err) { fail(err); result = undefined; }
      if (!okBtn.isConnected) return;
      okBtn.disabled = false;
      if (result !== false) closeDialog();
    });
    ($('#modal input, #modal textarea') || okBtn).focus();
  }
  const closeDialog = () => { $('#modal').innerHTML = ''; };

  function setFieldErrors(fieldErrors, fallbackSel) {
    let shown = false;
    for (const [k, v] of Object.entries(fieldErrors || {})) {
      const el = $(`[data-err="${k}"]`);
      if (el) { el.textContent = v; shown = true; }
    }
    if (!shown && fallbackSel && $(fallbackSel)) {
      $(fallbackSel).textContent = Object.values(fieldErrors || {}).join(' ');
      shown = !!Object.keys(fieldErrors || {}).length;
    }
    return shown;
  }
  const clearFieldErrors = () => $$('[data-err]').forEach(el => (el.textContent = ''));

  function counter(el, len, max) { el.textContent = `${len}/${max}`; el.classList.toggle('over', len > max); }

  function changelogPreview(v, kind, text) {
    return `<div class="lpreview-log"><h3>${esc(v)}</h3><div class="dm"><span class="lchip ${kind}">${kind === 'client' ? '游戏' : '启动器'}</span><span class="mono">${esc(v)}</span></div>${text && text.trim() ? `<div class="notes">${esc(text)}</div>` : '<p style="margin:0;color:var(--l-muted);font-size:12px">（还没有填写更新内容）</p>'}</div>`;
  }

  const steps = (names, at) => `<div class="wizard">${names.map((n, i) => `<span class="${i < at ? 'done' : i === at ? 'on' : ''}"><i>${i < at ? '✓' : i + 1}</i>${n}</span>`).join('')}</div>`;

  // 预检结果按网关的校验顺序展示：通过的一步打 ✓，失败的一步列出错误，之后的不显示（网关在第一处失败就停止）。
  function checkList(preview, stepDefs) {
    if (!preview) return '';
    const errors = preview.errors || [];
    const rows = [];
    let failed = false;
    for (const st of stepDefs) {
      const mine = errors.filter(e => st.codes.includes(e.code));
      if (mine.length) {
        mine.forEach(e => rows.push(`<div class="bad"><i>✕</i><span>${esc(e.message)}</span></div>`));
        if (st.extra) rows.push(st.extra(preview));
        failed = true;
        break;
      }
      rows.push(`<div class="ok"><i>✓</i><span>${st.ok(preview)}</span></div>`);
    }
    const known = stepDefs.flatMap(st => st.codes);
    errors.filter(e => !known.includes(e.code)).forEach(e => rows.push(`<div class="bad"><i>✕</i><span>${esc(e.message)}</span></div>`));
    if (!failed && !preview.valid && !errors.length) rows.push('<div class="bad"><i>✕</i><span>预检未通过</span></div>');
    return `<div class="checks">${rows.join('')}</div>`;
  }

  function filePicker(f, label, onText) {
    const html = `<div class="drop" id="drop"><b>${label}</b><input type="file" id="pickInput" accept=".json,application/json"><button class="btn" type="button" id="pick" ${f.busy ? 'disabled' : ''}>${f.busy ? '校验中…' : '选择文件'}</button></div>`;
    const wire = () => {
      const drop = $('#drop'), input = $('#pickInput');
      if (!drop) return;
      const take = async file => {
        if (!file || f.busy) return;
        if (file.size > MAX_MANIFEST_BYTES) { toast('文件超过 8 MB'); return; }
        let text;
        try { text = await file.text(); } catch { toast('读取文件失败'); return; }
        await onText(file.name, text);
      };
      $('#pick').addEventListener('click', () => input.click());
      input.addEventListener('change', () => take(input.files[0]));
      drop.addEventListener('dragover', e => { e.preventDefault(); drop.classList.add('over'); });
      drop.addEventListener('dragleave', () => drop.classList.remove('over'));
      drop.addEventListener('drop', e => { e.preventDefault(); drop.classList.remove('over'); take(e.dataTransfer.files[0]); });
    };
    return { html, wire };
  }

  async function copyText(btn, text) {
    try {
      await navigator.clipboard.writeText(text);
      btn.textContent = '已复制';
    } catch {
      const pre = $('#unusedList');
      if (pre) { const range = document.createRange(); range.selectNodeContents(pre); const sel = getSelection(); sel.removeAllRanges(); sel.addRange(range); }
      btn.textContent = '已选中，请按 Ctrl+C';
    }
  }

  /* ---------- 概览 ---------- */
  const home = {
    load: () => api('GET', 'events'),
    view() {
      const ov = S.ov, srv = S.srv, events = S.data || [];
      const h = health();
      const banners = [];
      if (ov.maintenance) banners.push('<div class="banner attn"><div class="b-text"><b>维护中</b></div><button class="btn sm" type="button" data-go="server">去服务端页</button></div>');
      if (!srv.bound) banners.push('<div class="banner crit"><div class="b-text"><b>还没有绑定服务端</b></div><button class="btn sm" type="button" data-go="server">去绑定</button></div>');
      else if (!healthy()) banners.push(`<div class="banner crit"><div class="b-text"><b>服务端${healthLabel(h)}</b>${srv.healthDetail ? `<span>${esc(srv.healthDetail)}</span>` : ''}</div><button class="btn sm" type="button" data-go="server">查看服务端</button></div>`);
      if (srv.bound && pvfMismatch()) banners.push(`<div class="banner crit"><div class="b-text"><b>服务端 PVF 与当前版本 ${esc(srv.pvf.clientVersion)} 不一致</b></div><button class="btn sm" type="button" data-go="server">查看服务端</button></div>`);
      const online = srv.lastSuccess && srv.lastSuccess.online !== undefined ? `在线 ${srv.lastSuccess.online}` : '';
      const sv = !srv.bound ? ['crit', '未绑定', ''] : healthy() ? ['ok', '健康', online] : [(HEALTH[h] || ['idle'])[0], healthLabel(h), esc(srv.address || '')];
      const ver = v => (v ? [`<span class="v mono">${esc(v.version)}</span>`, `${fmtTime(v.addedAt)} 添加`] : ['<span class="v">—</span>', '']);
      const [cv, cs] = ver(ov.content), [lv, ls] = ver(ov.launcher);
      const feed = ov.recentAudit.length
        ? ov.recentAudit.map(a => `<div class="feedrow"><time>${fmtTime(a.at)}</time><div>${esc(AUDIT[a.action] || a.action)} <span class="dim">${esc(auditTarget(a.action, a.target))}</span></div></div>`).join('')
        : '<div class="empty-line">无</div>';
      return `
        <div class="ph"><h1>概览</h1></div>
        ${banners.join('')}
        <section class="panel"><div class="stats">
          <div class="stat ${sv[0]}"><span class="l">服务端</span><span class="v">${sv[1]}</span><span class="s">${sv[2]}</span></div>
          <div class="stat ${ov.maintenance ? 'attn' : 'ok'}"><span class="l">当前状态</span><span class="v">${ov.maintenance ? '维护' : '开放'}</span><span class="s"></span></div>
          <div class="stat ${ov.content ? '' : 'idle'}"><span class="l">游戏版本</span>${cv}<span class="s">${cs}</span></div>
          <div class="stat ${ov.launcher ? '' : 'idle'}"><span class="l">启动器</span>${lv}<span class="s">${ls}</span></div>
          <div class="stat"><span class="l">公告</span><span class="v">${ov.noticeCount}</span><span class="s"></span></div>
          <div class="stat"><span class="l">活动</span><span class="v">${ov.activeEventCount}</span><span class="s">进行中 · 共 ${events.length} 个</span></div>
        </div></section>
        <section class="panel"><div class="panel-head"><h2>最近操作</h2><div class="tools"><button class="linkbtn" type="button" data-go="audit">全部 ›</button></div></div>
          ${feed}
        </section>`;
    },
  };

  /* ---------- 公告：只能添加和删除 ---------- */
  const notice = {
    load: () => api('GET', 'notices'),
    view() {
      const notices = S.data || [];
      return `
        <div class="ph"><h1>公告</h1><div class="tools"><button class="btn primary" type="button" id="addNotice">＋ 添加新公告</button></div></div>
        <section class="panel">
          ${notices.length ? `<div class="tablewrap"><table class="ledger"><thead><tr><th>公告</th><th>发布时间</th><th class="act"></th></tr></thead><tbody>
          ${notices.map((n, i) => `<tr class="${i >= NOTICE_PUBLIC ? 'dimrow' : ''}" data-notice-row="${n.id}"><td class="t"><b>${esc(n.title)}</b><small>${esc(n.body)}</small></td><td class="mono small nw">${fmtTime(n.publishedAt)}</td><td class="act"><button class="linkbtn crit" type="button" data-del-notice="${n.id}">删除</button></td></tr>`).join('')}
          </tbody></table></div>` : '<div class="empty-line">没有公告</div>'}
        </section>`;
    },
    wire() {
      const notices = S.data || [];
      $('#addNotice').addEventListener('click', () => startFlow(noticeFlow(notices)));
      $$('[data-del-notice]').forEach(b => b.addEventListener('click', () => {
        const n = notices.find(x => x.id === +b.dataset.delNotice);
        dialog({
          title: '删除这条公告？', body: `<p style="margin:0">「${esc(n.title)}」</p>`, ok: '删除', danger: true,
          onOk: async () => { await api('DELETE', `notices/${n.id}`); toast('公告已删除'); await refresh(); },
        });
      }));
    },
  };

  function noticeFlow(existing) {
    const draft = { title: '', body: '' };
    return {
      title: '添加新公告',
      view: () => `
        <div class="ph"><h1>添加新公告</h1></div>
        <div class="grid g-main-side">
          <section class="panel"><div class="panel-body form">
            <div class="field"><label for="nT">标题 <span class="counter" id="cT"></span></label><input class="input" id="nT" autocomplete="off" value="${esc(draft.title)}"><span class="err" data-err="title"></span></div>
            <div class="field"><label for="nB">内容 <span class="counter" id="cB"></span></label><textarea class="input" id="nB" rows="5">${esc(draft.body)}</textarea><span class="err" data-err="body"></span></div>
          </div>
          <div class="panel-foot"><span class="grow"></span><button class="btn" type="button" data-page="notice">取消</button><button class="btn primary" type="button" id="nPub">发布</button></div></section>
          <section class="panel"><div class="panel-head"><h2>启动器预览</h2></div><div class="panel-body" id="nPrev"></div></section>
        </div>`,
      wire: () => {
        const today = fmtDay(new Date());
        const upd = () => {
          draft.title = $('#nT').value; draft.body = $('#nB').value;
          counter($('#cT'), textLen(draft.title), LIMIT.noticeTitle);
          counter($('#cB'), textLen(draft.body), LIMIT.noticeBody);
          const rows = [{ title: draft.title || '（标题）', at: today }, ...existing.map(n => ({ title: n.title, at: fmtDay(new Date(n.publishedAt)) }))].slice(0, NOTICE_PUBLIC);
          $('#nPrev').innerHTML = `<div class="lprev"><div class="cap"><span>启动器首页 · 公告列表</span></div>${rows.map((n, i) => `<div class="lrow" ${i === 0 ? 'style="border-color:rgba(217,182,106,.6)"' : ''}><span class="k n">公告</span><span>${esc(n.title)}</span><time>${n.at}</time></div>`).join('')}
            <div class="lslide" style="min-height:0"><h3 style="font-size:14px">${esc(draft.title) || '（标题）'}</h3><p style="white-space:pre-wrap">${esc(draft.body) || '（内容）'}</p></div></div>`;
        };
        $('#nT').addEventListener('input', () => { $('#nT').classList.remove('bad'); upd(); });
        $('#nB').addEventListener('input', () => { $('#nB').classList.remove('bad'); upd(); });
        upd(); $('#nT').focus();
        $('#nPub').addEventListener('click', () => {
          clearFieldErrors();
          const title = draft.title.trim(), body = draft.body.trim();
          const errs = {};
          if (!title) errs.title = '标题不能为空';
          else if (textLen(title) > LIMIT.noticeTitle) errs.title = `标题不能超过 ${LIMIT.noticeTitle} 字`;
          if (!body) errs.body = '内容不能为空';
          else if (textLen(body) > LIMIT.noticeBody) errs.body = `内容不能超过 ${LIMIT.noticeBody} 字`;
          if (Object.keys(errs).length) {
            setFieldErrors(errs);
            (errs.title ? $('#nT') : $('#nB')).classList.add('bad');
            (errs.title ? $('#nT') : $('#nB')).focus();
            return;
          }
          dialog({
            title: '发布这条公告？', body: `<p style="margin:0">「${esc(title)}」</p>`, ok: '发布',
            onOk: async () => {
              try {
                await api('POST', 'notices', { title, body });
              } catch (err) {
                if (err.status === 400 && setFieldErrors(err.fieldErrors)) return true;
                throw err;
              }
              await go('notice'); toast('公告已发布');
              return true;
            },
          });
        });
      },
    };
  }

  /* ---------- 活动：看板 ---------- */
  function evState(e, now) {
    if (e.startsAt && new Date(e.startsAt).getTime() > now) return 'upcoming';
    if (e.endsAt && new Date(e.endsAt).getTime() <= now) return 'ended';
    return 'running';
  }
  const event = {
    load: () => api('GET', 'events'),
    view() {
      const events = S.data || [];
      const now = Date.now();
      const col = (key, title) => {
        const startKey = e => (e.startsAt ? Date.parse(e.startsAt) : Number.MIN_SAFE_INTEGER);
        const list = events.filter(e => evState(e, now) === key).sort((a, b) => startKey(a) - startKey(b) || a.id - b.id);
        return `<div class="col" data-col="${key}"><div class="col-head">${title}<span class="count">${list.length}</span></div>
          ${list.map(e => `<article class="card ${e.carousel ? 'feat' : ''} ${key === 'ended' ? 'ended' : ''}" data-event="${e.id}"><div class="top"><b>${esc(e.name)}</b>${e.carousel ? '<span class="chip accent">轮播</span>' : ''}</div>
            ${e.summary ? `<p>${esc(e.summary)}</p>` : ''}<time>${e.startsAt ? fmtTime(e.startsAt) : '即日起'} → ${e.endsAt ? fmtTime(e.endsAt) : '长期'}</time>
            <div class="acts"><button class="linkbtn" type="button" data-edit-ev="${e.id}">编辑</button><button class="linkbtn crit" type="button" data-del-ev="${e.id}">删除</button></div></article>`).join('') || '<div class="empty-line" style="padding:16px 4px">无</div>'}
        </div>`;
      };
      return `
        <div class="ph"><h1>活动</h1><div class="tools"><button class="btn primary" type="button" id="addEvent">＋ 创建新活动</button></div></div>
        <div class="board">${col('upcoming', '即将开始')}${col('running', '进行中')}${col('ended', '已结束')}</div>`;
    },
    wire() {
      const events = S.data || [];
      $('#addEvent').addEventListener('click', () => eventDialog(null));
      $$('[data-edit-ev]').forEach(b => b.addEventListener('click', () => eventDialog(events.find(e => e.id === +b.dataset.editEv))));
      $$('[data-del-ev]').forEach(b => b.addEventListener('click', () => {
        const e = events.find(x => x.id === +b.dataset.delEv);
        dialog({
          title: '删除这个活动？', body: `<p style="margin:0">「${esc(e.name)}」</p>`, ok: '删除', danger: true,
          onOk: async () => { await api('DELETE', `events/${e.id}`); toast('活动已删除'); await refresh(); },
        });
      }));
    },
  };

  function eventDialog(e) {
    const isNew = !e;
    const v0 = e || { name: '', summary: '', startsAt: null, endsAt: null, carousel: false };
    dialog({
      title: isNew ? '创建新活动' : '编辑活动', ok: isNew ? '创建' : '保存',
      body: `<div class="form">
        <div class="field"><label for="eT">名称 <span class="counter" id="ceT"></span></label><input class="input" id="eT" autocomplete="off" value="${esc(v0.name)}"><span class="err" data-err="name"></span></div>
        <div class="field"><label for="eS">简介 <span class="counter" id="ceS"></span></label><textarea class="input" id="eS" rows="2">${esc(v0.summary)}</textarea><span class="err" data-err="summary"></span></div>
        <div class="fgrid"><div class="field"><label for="eA">开始</label><input class="input" type="datetime-local" id="eA" value="${toLocalInput(v0.startsAt)}"><span class="err" data-err="startsAt"></span></div>
          <div class="field"><label for="eB">结束</label><input class="input" type="datetime-local" id="eB" value="${toLocalInput(v0.endsAt)}"><span class="err" data-err="endsAt"></span></div></div>
        <label class="check"><input type="checkbox" id="eF" ${v0.carousel ? 'checked' : ''}><span>进入首页轮播</span></label>
        <div class="field"><span class="err" data-err="carousel"></span><span class="err" id="eErr"></span></div></div>`,
      onOk: async () => {
        clearFieldErrors(); $('#eErr').textContent = '';
        const v = { name: $('#eT').value.trim(), summary: $('#eS').value.trim(), startsAt: fromLocalInput($('#eA').value), endsAt: fromLocalInput($('#eB').value), carousel: $('#eF').checked };
        const errs = {};
        if (!v.name) errs.name = '请填写活动名称';
        else if (textLen(v.name) > LIMIT.eventName) errs.name = `名称不能超过 ${LIMIT.eventName} 字`;
        if (textLen(v.summary) > LIMIT.eventSummary) errs.summary = `简介不能超过 ${LIMIT.eventSummary} 字`;
        if (v.startsAt && v.endsAt && new Date(v.endsAt) <= new Date(v.startsAt)) errs.endsAt = '结束时间必须晚于开始时间';
        if (Object.keys(errs).length) { setFieldErrors(errs); return false; }
        try {
          if (isNew) await api('POST', 'events', v); else await api('PUT', `events/${e.id}`, v);
        } catch (err) {
          if (err.status === 400) { if (!setFieldErrors(err.fieldErrors)) $('#eErr').textContent = err.message; return false; }
          throw err;
        }
        toast(isNew ? '活动已创建' : '活动已保存');
        await refresh();
        return true;
      },
    });
    const upd = () => { counter($('#ceT'), textLen($('#eT').value), LIMIT.eventName); counter($('#ceS'), textLen($('#eS').value), LIMIT.eventSummary); };
    $('#eT').addEventListener('input', upd); $('#eS').addEventListener('input', upd); upd();
  }

  /* ---------- 版本：只能添加，最新一条有效 ---------- */
  const rel = {
    load: async () => {
      const [content, launcher, cos] = await Promise.all([api('GET', 'versions/content'), api('GET', 'versions/launcher'), api('GET', 'downloads/credentials')]);
      return { content, launcher, cos };
    },
    view() {
      const isContent = S.relTab === 'content';
      const list = (S.data && S.data[S.relTab]) || [];
      if (!list.some(x => x.id === S.relSel)) S.relSel = list.length ? list[0].id : null;
      const sel = list.find(x => x.id === S.relSel);
      const chip = r => (r === list[0] ? '<span class="chip ok">当前有效</span>' : '<span class="chip">历史</span>');
      const row = (r, i, cells) => `<tr class="clickable ${r.id === S.relSel ? 'sel' : ''} ${i ? 'dimrow' : ''}" data-rsel="${r.id}">${cells}</tr>`;
      const table = !list.length ? '<div class="empty-line">无</div>' : isContent
        ? `<div class="tablewrap"><table class="ledger"><thead><tr><th>版本</th><th>状态</th><th>文件</th><th>对象地址</th><th>添加</th></tr></thead><tbody>
            ${list.map((r, i) => row(r, i, `<td class="mono">${esc(r.version)}</td><td>${chip(r)}</td><td class="small nw">${r.fileCount ?? '—'} · ${fmtBytes(r.totalSize)}</td><td class="mono small nw">${esc((r.objectBase || '').replace(/^https?:\/\//, ''))}</td><td class="small faint nw">${fmtTime(r.addedAt)}</td>`)).join('')}</tbody></table></div>`
        : `<div class="tablewrap"><table class="ledger"><thead><tr><th>版本</th><th>状态</th><th>安装包</th><th>添加</th></tr></thead><tbody>
            ${list.map((r, i) => row(r, i, `<td class="mono">${esc(r.version)}</td><td>${chip(r)}</td><td class="small nw">${fmtBytes(r.size)}</td><td class="small faint nw">${fmtTime(r.addedAt)}</td>`)).join('')}</tbody></table></div>`;
      const detail = !sel ? '' : isContent
        ? `<section class="panel"><div class="panel-head"><h2 class="mono">${esc(sel.version)}</h2>${chip(sel)}</div>
           <div class="panel-body form"><dl class="kv"><dt>对象地址</dt><dd class="mono">${esc(sel.objectBase || '—')}</dd><dt>文件</dt><dd>${sel.fileCount ?? '—'} 个 · ${fmtBytes(sel.totalSize)}</dd><dt>Script.pvf</dt><dd class="mono">${esc(sel.pvfSha256 || '—')}</dd><dt>添加</dt><dd>${fmtFull(sel.addedAt)}</dd></dl>
           <div class="sub-title">更新内容</div>${changelogPreview(sel.version, 'client', sel.notes)}</div></section>`
        : `<section class="panel"><div class="panel-head"><h2>启动器 <span class="mono">${esc(sel.version)}</span></h2>${chip(sel)}</div>
           <div class="panel-body form"><dl class="kv"><dt>安装包</dt><dd class="mono">${esc(sel.url || '—')}</dd><dt>大小</dt><dd>${fmtBytes(sel.size)}</dd><dt>sha256</dt><dd class="mono">${esc(sel.sha256 || '—')}</dd><dt>添加</dt><dd>${fmtFull(sel.addedAt)}</dd></dl>
           <div class="sub-title">更新内容</div>${changelogPreview(sel.version, 'launcher', sel.notes)}</div></section>`;
      return `
        <div class="ph"><h1>版本</h1>
          <div class="tools"><div class="tabs"><button type="button" data-rtab="content" aria-pressed="${isContent}">游戏内容</button><button type="button" data-rtab="launcher" aria-pressed="${!isContent}">启动器</button></div>
            ${isContent ? keyButton() : ''}
            <button class="btn primary" type="button" id="addVer">＋ 添加${isContent ? '游戏' : '启动器'}版本</button></div></div>
        <div class="grid g-main-side"><section class="panel">${table}</section>${detail}</div>`;
    },
    wire() {
      $$('[data-rtab]').forEach(b => b.addEventListener('click', () => { S.relTab = b.dataset.rtab; S.relSel = null; render(); }));
      $$('[data-rsel]').forEach(r => r.addEventListener('click', () => { S.relSel = +r.dataset.rsel; render(); }));
      const data = S.data || { content: [], launcher: [] };
      $('#addVer').addEventListener('click', () => startFlow(S.relTab === 'content' ? contentFlow(data.content[0]) : launcherFlow(data.launcher[0])));
      $('#keyBtn')?.addEventListener('click', () => keyDialog(false));
    },
  };

  /* ---------- 授权 key：网关用它给私有存储桶里的对象签发下载链接 ---------- */
  // 填写或重填后先验证，通过后才能保存；改动任何一项都要重新验证。保存时只交验证编号，密钥不再传第二遍。
  const cosState = () => (S.data && S.data.cos) || { configured: false };
  const keyButton = () => {
    const c = cosState();
    return `<button class="btn" type="button" id="keyBtn"><span class="pill ${c.configured ? 'ok' : 'attn'}"><i></i></span>${c.configured ? '查看授权 key' : '添加授权 key'}</button>`;
  };
  const CHECK_ICON = { ok: '✓', bad: '✕', warn: '!' };
  const checkRows = checks => `<div class="checks">${checks.map(c => `<div class="${c.status}"><i>${CHECK_ICON[c.status] || ''}</i><span>${esc(c.text)}</span></div>`).join('')}</div>`;

  function keyDialog(refill) {
    const c = cosState();
    const edit = refill || !c.configured;
    const title = !c.configured ? '添加授权 key' : edit ? '重填授权 key' : '授权 key';
    const fromAdmin = c.configured && c.source === 'admin';
    const body = edit
      ? `<div class="form">
          <div class="fgrid"><div class="field"><label for="kB">存储桶</label><input class="input mono" id="kB" autocomplete="off" placeholder="名称-APPID" value="${esc(c.bucket || '')}"><span class="err" data-err="bucket"></span></div>
            <div class="field"><label for="kR">地域</label><input class="input mono" id="kR" autocomplete="off" placeholder="ap-beijing" value="${esc(c.region || '')}"><span class="err" data-err="region"></span></div></div>
          <div class="field"><label for="kI">SecretId</label><input class="input mono" id="kI" autocomplete="off"><span class="err" data-err="secretId"></span></div>
          <div class="field"><label for="kK">SecretKey</label><input class="input mono" id="kK" type="password" autocomplete="new-password"><span class="hint">保存后不再显示</span><span class="err" data-err="secretKey"></span></div>
          <div id="kRes"></div></div>`
      : `<dl class="kvlist" style="border:1px solid var(--line);border-radius:4px">
          <dt>存储桶</dt><dd class="mono">${esc(c.bucket)}</dd><dt>地域</dt><dd class="mono">${esc(c.region)}</dd>
          <dt>SecretId</dt><dd class="mono">${esc(c.secretIdMask)}</dd><dt>SecretKey</dt><dd class="faint">已保存，不显示</dd>
          ${fromAdmin
            ? `<dt>验证</dt><dd><span class="pill ok"><i></i>通过</span><span class="faint small" style="margin-left:8px">${fmtFull(c.savedAt)}${c.verifiedVersion ? ` · 版本 ${esc(c.verifiedVersion)}` : ''}</span></dd>`
            : '<dt>来源</dt><dd>配置文件（环境变量）</dd>'}</dl>`;
    const foot = edit
      ? '<button class="btn" type="button" data-x>取消</button><button class="btn" type="button" id="kTest">验证</button><button class="btn primary" type="button" id="kSave" disabled>保存</button>'
      : '<button class="btn" type="button" id="kRe">重填</button><span style="flex:1"></span><button class="btn primary" type="button" data-x>关闭</button>';
    $('#modal').innerHTML = `<div class="scrim"><div class="dialog" role="dialog" aria-modal="true" aria-labelledby="dlg-t"><header><h3 id="dlg-t">${title}</h3></header><div class="body">${body}</div><footer>${foot}</footer></div></div>`;
    $$('#modal [data-x]').forEach(b => b.addEventListener('click', closeDialog));
    if (!edit) { $('#kRe').addEventListener('click', () => keyDialog(true)); $('#kRe').focus(); return; }

    const ids = ['kB', 'kR', 'kI', 'kK'];
    let verificationId = null;
    const reset = () => { verificationId = null; $('#kSave').disabled = true; $('#kRes').innerHTML = ''; };
    ids.forEach(id => $(`#${id}`).addEventListener('input', () => { reset(); clearFieldErrors(); }));
    $(c.bucket ? '#kI' : '#kB').focus();

    $('#kTest').addEventListener('click', async () => {
      clearFieldErrors(); reset();
      const btn = $('#kTest'); btn.disabled = true; btn.textContent = '验证中…';
      const req = { bucket: $('#kB').value.trim(), region: $('#kR').value.trim(), secretId: $('#kI').value.trim(), secretKey: $('#kK').value.trim() };
      let res;
      try {
        res = await api('POST', 'downloads/credentials/verify', req);
      } catch (err) {
        if (!btn.isConnected) return;
        btn.disabled = false; btn.textContent = '验证';
        if (err.handled) return;
        if (err.status === 400 && setFieldErrors(err.fieldErrors)) return;
        $('#kRes').innerHTML = checkRows([{ status: 'bad', text: err.message }]);
        return;
      }
      if (!btn.isConnected) return;
      btn.disabled = false; btn.textContent = '验证';
      $('#kRes').innerHTML = checkRows(res.checks || []);
      verificationId = res.ok ? res.verificationId : null;
      $('#kSave').disabled = !verificationId;
    });

    $('#kSave').addEventListener('click', async () => {
      if (!verificationId) return;
      const btn = $('#kSave'); btn.disabled = true;
      try {
        await api('POST', 'downloads/credentials', { verificationId });
        closeDialog();
        toast(c.configured ? '授权 key 已更换，立即生效' : '授权 key 已保存，立即生效');
        await refresh();
      } catch (err) {
        if (!btn.isConnected || err.handled) return;
        $('#kRes').innerHTML = checkRows([{ status: 'bad', text: err.message }]);
      }
    });
  }

  const CONTENT_STEPS = f => [
    { codes: ['signing_key_not_configured', 'invalid_signature'], ok: () => '签名有效' },
    { codes: ['invalid_manifest'], ok: () => `版本文件格式正确：<b class="mono">${esc(f.fileName)}</b>` },
    { codes: ['version_not_greater'], ok: p => (p.baseVersion ? `版本号 <b class="mono">${esc(p.version)}</b> 大于当前有效版本 <span class="mono">${esc(p.baseVersion)}</span>` : `版本号 <b class="mono">${esc(p.version)}</b>`) },
    {
      codes: ['object_unavailable'], ok: p => `抽查 ${(p.spotChecks || []).length} 个文件均可下载`,
      extra: p => (p.spotChecks || []).filter(c => !c.ok).map(c => `<div class="bad"><i></i><span class="mono small">${esc(c.url)} · ${c.statusCode ?? esc(c.detail || '')}</span></div>`).join(''),
    },
  ];

  function contentFlow(current) {
    const f = { step: 0, fileName: '', manifest: null, preview: null, busy: false, notes: '', confirms: [false, false, false], maintenance: false };
    const NAMES = ['上传版本文件', '填写更新内容', '确认并添加'];
    const picker = filePicker(f, '拖入版本文件，或点击选择', async (name, text) => {
      f.busy = true; render();
      try {
        f.preview = await api('POST', 'versions/content/preview', { manifest: text });
        f.fileName = name; f.manifest = text;
      } catch (err) { fail(err); }
      f.busy = false; render();
    });
    const summary = p => `<dl class="kv"><dt>版本号</dt><dd class="mono">${esc(p.version)}</dd><dt>CDN 地址</dt><dd class="mono">${esc(p.objectBase || '—')}</dd><dt>文件</dt><dd>${p.fileCount ?? '—'} 个 · ${fmtBytes(p.totalSize)}</dd><dt>Script.pvf</dt><dd class="mono">${esc(p.pvfSha256 || '—')}</dd>
      ${p.baseVersion ? `<dt>相对 ${esc(p.baseVersion)}</dt><dd>新增或变更 ${p.changedFiles} 个（玩家需下载 ${fmtBytes(p.downloadBytes)}）；不再使用 ${(p.unusedObjects || []).length} 个（${fmtBytes(p.unusedBytes)}）</dd>` : p.changedFiles !== undefined ? `<dt>玩家需下载</dt><dd>${p.changedFiles} 个 · ${fmtBytes(p.downloadBytes)}</dd>` : ''}</dl>`;
    return {
      title: '添加游戏版本',
      view: () => {
        const p = f.preview;
        if (f.step === 0) return `
          <div class="ph"><h1>添加游戏版本</h1></div>
          ${steps(NAMES, 0)}
          <section class="panel"><div class="panel-body form">
            ${p && !f.busy ? `${checkList(p, CONTENT_STEPS(f))}${p.version ? summary(p) : ''}<button class="linkbtn" type="button" id="reFile" style="justify-self:start">换一个文件</button>` : picker.html}
          </div><div class="panel-foot"><span class="grow"></span><button class="btn" type="button" data-page="rel">取消</button><button class="btn primary" type="button" id="next" ${p && p.valid && !f.busy ? '' : 'disabled'}>下一步</button></div></section>`;
        if (f.step === 1) return `
          <div class="ph"><h1>添加游戏版本 <span class="mono">${esc(p.version)}</span></h1></div>
          ${steps(NAMES, 1)}
          <div class="grid g-main-side"><section class="panel"><div class="panel-body form">
            <div class="field"><label for="vNotes">更新内容 <span class="counter" id="cNotes"></span></label><textarea class="input" id="vNotes" rows="14">${esc(f.notes)}</textarea><span class="err" data-err="notes"></span></div>
          </div><div class="panel-foot"><span class="grow"></span><button class="btn" type="button" id="back">上一步</button><button class="btn primary" type="button" id="next">下一步</button></div></section>
          <section class="panel"><div class="panel-head"><h2>启动器预览</h2></div><div class="panel-body" id="lp"></div></section></div>`;
        return `
          <div class="ph"><h1>添加游戏版本 <span class="mono">${esc(p.version)}</span></h1></div>
          ${steps(NAMES, 2)}
          <div class="grid g-main-side"><section class="panel"><div class="panel-head"><h2>请确认已按顺序完成</h2></div><div class="panel-body form">
            ${f.maintenance ? '<div class="banner ok" style="padding:8px 12px"><div class="b-text small"><b>当前处于维护中</b></div></div>' : '<div class="banner attn" id="notMaint" style="padding:8px 12px"><div class="b-text small"><b>当前不是维护状态</b></div></div>'}
            ${['已切换为维护（"服务端"页）', `游戏服务端已更新为与 ${esc(p.version)} 对应的版本`, `${esc(p.version)} 的文件已全部上传到 CDN`].map((t, i) => `<label class="check"><input type="checkbox" data-cf="${i}" ${f.confirms[i] ? 'checked' : ''}><span>${t}</span></label>`).join('')}
            <dl class="kv"><dt>当前有效</dt><dd class="mono">${esc(current ? current.version : '—')} → <b>${esc(p.version)}</b></dd><dt>玩家需下载</dt><dd>${fmtBytes(p.downloadBytes)}</dd></dl>
          </div><div class="panel-foot"><span class="grow"></span><button class="btn" type="button" id="back">上一步</button><button class="btn primary" type="button" id="add" ${f.confirms.every(Boolean) ? '' : 'disabled'}>添加 ${esc(p.version)}</button></div></section>
          <section class="panel"><div class="panel-head"><h2>更新内容</h2></div><div class="panel-body">${changelogPreview(p.version, 'client', f.notes)}</div></section></div>`;
      },
      wire: () => {
        const readNotes = () => { if ($('#vNotes')) f.notes = $('#vNotes').value; };
        if (f.step === 0) {
          picker.wire();
          $('#reFile')?.addEventListener('click', () => { f.preview = null; f.manifest = null; render(); });
        }
        $('#back')?.addEventListener('click', () => { readNotes(); f.step--; render(); });
        if (f.step === 1) {
          const upd = () => { readNotes(); $('#cNotes').textContent = `${textLen(f.notes)} 字`; $('#lp').innerHTML = changelogPreview(f.preview.version, 'client', f.notes); };
          $('#vNotes').addEventListener('input', () => { $('[data-err="notes"]').textContent = ''; upd(); });
          upd(); $('#vNotes').focus();
        }
        $('#next')?.addEventListener('click', async () => {
          if (f.step === 1) {
            readNotes();
            if (!f.notes.trim()) { $('[data-err="notes"]').textContent = '请填写更新内容'; $('#vNotes').focus(); return; }
            try { f.maintenance = (await api('GET', 'overview')).maintenance; } catch (err) { fail(err); return; }
          }
          f.step++; render();
        });
        $$('[data-cf]').forEach(c => c.addEventListener('change', () => { f.confirms[+c.dataset.cf] = c.checked; $('#add').disabled = !f.confirms.every(Boolean); }));
        $('#add')?.addEventListener('click', async () => {
          const btn = $('#add');
          btn.disabled = true;
          let res;
          try {
            res = await api('POST', 'versions/content', { manifest: f.manifest, notes: f.notes });
          } catch (err) {
            if (err.handled) return;
            if (err.status === 400 && err.body && err.body.preview) { f.preview = err.body.preview; f.step = 0; render(); }
            else if (err.status === 400 && err.fieldErrors.notes) { f.step = 1; render(); setFieldErrors(err.fieldErrors); }
            else if (btn.isConnected) btn.disabled = false;
            toast(err.message);
            return;
          }
          S.relTab = 'content'; S.relSel = res.version.id;
          await go('rel');
          const prev = S.data && S.data.content ? S.data.content.find(x => x.version === res.preview.baseVersion) : null;
          const base = prev && prev.objectBase ? prev.objectBase.replace(/\/?$/, '/') : '';
          const unused = res.preview.unusedObjects || [];
          const listText = unused.map(sha => base + objectPath(sha)).join('\n');
          dialog({
            title: `${esc(res.version.version)} 已成为有效版本`, ok: '知道了', wide: true, noCancel: true,
            body: unused.length
              ? `<p style="margin:0">不再使用的对象 <b>${unused.length} 个</b>（${fmtBytes(res.preview.unusedBytes)}）</p><pre class="json" id="unusedList">${esc(listText)}</pre><button class="btn sm" type="button" id="copyUnused" style="justify-self:start">复制清单</button>`
              : '<p style="margin:0">没有不再使用的对象</p>',
          });
          $('#copyUnused')?.addEventListener('click', e => copyText(e.currentTarget, listText));
        });
      },
    };
  }

  const LAUNCHER_STEPS = [
    { codes: ['signing_key_not_configured', 'invalid_signature'], ok: () => '签名有效' },
    { codes: ['invalid_manifest'], ok: () => '配置文件格式正确' },
    { codes: ['version_not_greater'], ok: p => (p.baseVersion ? `版本号 <b class="mono">${esc(p.version)}</b> 大于当前有效版本 <span class="mono">${esc(p.baseVersion)}</span>` : `版本号 <b class="mono">${esc(p.version)}</b>`) },
    { codes: ['package_unavailable', 'package_mismatch'], ok: () => 'CDN 上的安装包可以下载，sha256 与大小一致' },
  ];

  function launcherFlow(current) {
    const f = { fileName: '', manifest: null, preview: null, busy: false, notes: '' };
    const picker = filePicker(f, '拖入启动器配置文件，或点击选择', async (name, text) => {
      f.busy = true; render();
      try {
        f.preview = await api('POST', 'versions/launcher/preview', { manifest: text });
        f.fileName = name; f.manifest = text;
      } catch (err) { fail(err); }
      f.busy = false; render();
    });
    return {
      title: '添加启动器版本',
      view: () => {
        const p = f.preview;
        const ready = p && p.valid && !f.busy;
        const cfg = p && p.version ? { version: p.version, url: p.url, sha256: p.sha256, size: p.size } : current ? { version: current.version, url: current.url, sha256: current.sha256, size: current.size } : null;
        return `
        <div class="ph"><h1>添加启动器版本</h1></div>
        <div class="grid g-main-side"><section class="panel"><div class="panel-body form">
          ${p && !f.busy ? `${checkList(p, LAUNCHER_STEPS)}
              ${p.version ? `<dl class="kv"><dt>版本号</dt><dd class="mono">${esc(p.version)}</dd><dt>安装包</dt><dd class="mono">${esc(p.url || '—')}</dd><dt>大小</dt><dd>${fmtBytes(p.size)}</dd><dt>sha256</dt><dd class="mono">${esc(p.sha256 || '—')}</dd></dl>` : ''}
              <button class="linkbtn" type="button" id="reFile" style="justify-self:start">换一个文件</button>
              ${p.valid ? `<div class="field"><label for="ln">更新内容</label><textarea class="input" id="ln" rows="6">${esc(f.notes)}</textarea><span class="err" data-err="notes"></span></div>` : ''}`
            : picker.html}
        </div><div class="panel-foot"><span class="grow"></span><button class="btn" type="button" data-page="rel">取消</button><button class="btn primary" type="button" id="add" ${ready ? '' : 'disabled'}>添加${ready ? ` ${esc(p.version)}` : ''}</button></div></section>
        <section class="panel"><div class="panel-head"><h2>写入后的启动器配置</h2></div><div class="panel-body">${cfg ? `<pre class="json" id="lj">${json(cfg)}</pre>` : '<div class="empty-line">无</div>'}</div></section></div>`;
      },
      wire: () => {
        picker.wire();
        $('#reFile')?.addEventListener('click', () => { f.preview = null; f.manifest = null; render(); });
        $('#ln')?.addEventListener('input', () => { f.notes = $('#ln').value; $('[data-err="notes"]').textContent = ''; });
        $('#add').addEventListener('click', () => {
          const p = f.preview;
          if (!p || !p.valid) return;
          if ($('#ln')) f.notes = $('#ln').value;
          if (!f.notes.trim()) { $('[data-err="notes"]').textContent = '请填写更新内容'; $('#ln').focus(); return; }
          dialog({
            title: `添加启动器 ${esc(p.version)}？`, ok: '添加',
            body: `<dl class="kv"><dt>当前有效</dt><dd class="mono">${esc(p.baseVersion || '—')} → <b>${esc(p.version)}</b></dd></dl>`,
            onOk: async () => {
              let res;
              try {
                res = await api('POST', 'versions/launcher', { manifest: f.manifest, notes: f.notes });
              } catch (err) {
                if (err.handled) return true;
                if (err.status === 400) {
                  if (err.body && err.body.preview) f.preview = err.body.preview;
                  render();
                  setFieldErrors(err.fieldErrors);
                  toast(err.message);
                  return true;
                }
                throw err;
              }
              S.relTab = 'launcher'; S.relSel = res.version.id;
              await go('rel');
              toast(`启动器 ${res.version.version} 已成为有效版本`);
              return true;
            },
          });
        });
      },
    };
  }

  /* ---------- 服务端：绑定后才有维护开关和状态列表 ---------- */
  const server = {
    view() {
      const srv = S.srv;
      if (!srv.bound || S.rebind) return `
        <div class="ph"><h1>服务端</h1></div>
        <section class="panel bind"><div class="panel-head"><h2>绑定服务端</h2></div><div class="panel-body form">
          <div class="field"><label for="bN">服务器名称</label><input class="input" id="bN" maxlength="20" autocomplete="off" value="${esc(S.rebind ? srv.name : '')}"><span class="err" data-err="name"></span></div>
          <div class="field"><label for="bA">地址</label><input class="input mono" id="bA" autocomplete="off" value="${esc(S.rebind ? srv.address : '')}"><span class="err" data-err="address"></span></div>
          <div class="field"><label for="bT">授权 token</label><input class="input mono" id="bT" type="password" autocomplete="new-password"><span class="err" data-err="token"></span></div>
          <div id="bRes"></div>
        </div><div class="panel-foot"><span class="grow"></span>${S.rebind ? '<button class="btn" type="button" id="bCancel">取消</button>' : ''}<button class="btn primary" type="button" id="bOk">绑定</button></div></section>`;
      const on = srv.maintenance;
      const h = srv.health;
      const up = h === 'healthy';
      const last = srv.lastSuccess || {};
      const stale = html => (up ? html : `<span class="stale">${html}</span>`);
      const dash = '<span class="faint">—</span>';
      const val = (v, mono = true) => (v === undefined || v === null || v === '' ? dash : stale(mono ? `<span class="mono">${esc(v)}</span>` : esc(v)));
      const pvf = srv.pvf || {};
      const tip = `服务端 PVF sha256：${pvf.serverPvf || '—'}\n客户端 ${pvf.clientVersion || '—'} PVF sha256：${pvf.clientPvf || '—'}\nPVF 不一致，请检查`;
      const statusDetail = up
        ? (srv.lastPolledAt ? `${ago(srv.lastPolledAt)}响应` : '')
        : [srv.healthDetail, srv.lastSuccessAt ? `最后成功 ${fmtFull(srv.lastSuccessAt)}` : ''].filter(Boolean).join(' · ');
      const rows = [
        ['地址', `<span class="mono">${esc(srv.address)}</span>`],
        ['授权 token', `<span class="mono">${esc(srv.tokenMask || '')}</span>`],
        ['版本', val(last.version)],
        ['状态', `<span class="pill ${(HEALTH[h] || ['idle'])[0]}" id="healthPill"><i></i>${healthLabel(h)}</span>${statusDetail ? ` <span class="faint small" style="margin-left:8px">${esc(statusDetail)}</span>` : ''}`],
        ['PVF', pvf.serverPvf ? `${pvf.pvfMatch === false ? `<span class="warn-tip" id="pvfWarn" tabindex="0" data-tip="${esc(tip)}">${svg('warn')}</span>` : ''}${val(pvf.serverPvf)}` : dash],
        ['在线人数', val(last.online, false)],
        ['频道端口', last.channel ? val(`${last.channel.host}:${last.channel.port}`) : dash],
        ['游戏端口', last.gamePorts && last.gamePorts.length ? val(last.gamePorts.join(', ')) : dash],
        ['后台路径', val(last.admin)],
        ['登录接口', val(last.login)],
      ];
      return `
        <div class="ph"><h1>服务端</h1></div>
        <section class="panel"><div class="panel-head"><h2>${esc(srv.name)}</h2><span class="pill ${on ? 'crit' : 'ok'}" id="gwState"><i></i>${on ? '维护' : '开放'}</span>
            <div class="tools"><button class="switch" type="button" id="sw" role="switch" aria-checked="${!on}" aria-label="开放或维护"><span class="track"><span class="knob"></span></span></button></div></div>
          <dl class="kvlist" id="srvRows">${rows.map(([k, v]) => `<dt>${k}</dt><dd>${v}</dd>`).join('')}</dl>
          <div class="panel-foot"><span class="grow"></span><button class="btn sm" type="button" id="sRefresh">刷新</button><button class="btn sm danger" type="button" id="sRebind">更换绑定</button></div>
        </section>`;
    },
    wire() {
      const srv = S.srv;
      if (!srv.bound || S.rebind) {
        $('#bCancel')?.addEventListener('click', () => { S.rebind = false; render(); });
        ['bN', 'bA', 'bT'].forEach(id => $(`#${id}`).addEventListener('input', () => { $('#bRes').innerHTML = ''; $(`#${id}`).nextElementSibling.textContent = ''; }));
        const doBind = async () => {
          clearFieldErrors(); $('#bRes').innerHTML = '';
          const name = $('#bN').value.trim(), address = $('#bA').value.trim(), token = $('#bT').value;
          const btn = $('#bOk'); btn.disabled = true; btn.textContent = '连接中…';
          let res;
          try {
            res = await api('POST', 'server/bind', { name, address, token });
          } catch (err) {
            if (!btn.isConnected) return;
            btn.disabled = false; btn.textContent = '绑定';
            if (err.handled) return;
            if (err.status === 400 && setFieldErrors(err.fieldErrors)) return;
            $('#bRes').innerHTML = `<div class="checks"><div class="bad"><i>✕</i><span>${esc(err.message)}</span></div></div>`;
            return;
          }
          S.rebind = false; S.srv = res;
          toast(`已绑定 ${res.name}`);
          await refresh();
        };
        // 更换绑定会立即替换玩家要连的服务器，和维护切换同样需要二次确认。
        $('#bOk').addEventListener('click', () => {
          if (!S.rebind) { doBind(); return; }
          dialog({ title: `更换绑定为 ${esc($('#bN').value.trim())}（${esc($('#bA').value.trim())}）？`, danger: true, ok: '确定更换', onOk: () => { doBind(); } });
        });
        return;
      }
      // 切换必须二次确认；确认前开关不动，取消时保持原状。
      $('#sw').addEventListener('click', () => {
        const toMaint = !srv.maintenance;
        const hb = srv.health && srv.health !== 'healthy' ? `<p style="margin:0">服务端状态：<b style="color:var(--crit)">${healthLabel(srv.health)}</b></p>` : '';
        dialog({
          title: toMaint ? '切换为维护？' : '切换为开放？', danger: true, ok: toMaint ? '确定切换为维护' : '确定切换为开放',
          body: toMaint ? '' : hb,
          onOk: async () => {
            await api('PUT', 'maintenance', { maintenance: toMaint });
            toast(toMaint ? '已切换为维护' : '已切换为开放');
            await refresh();
          },
        });
      });
      $('#sRefresh').addEventListener('click', async () => {
        const btn = $('#sRefresh'); btn.disabled = true;
        try {
          const res = await api('POST', 'server/refresh', {});
          toast(res.health === 'healthy' ? '已刷新' : `刷新失败：${res.healthDetail || healthLabel(res.health)}`);
          await refresh();
        } catch (err) { fail(err); if (btn.isConnected) btn.disabled = false; }
      });
      $('#sRebind').addEventListener('click', () => { S.rebind = true; stopPolling(); render(); $('#bT').focus(); });
      // 页面打开期间每 10 秒刷新一次；切走、进入绑定表单或打开对话框时不刷新。
      stopPolling();
      S.timer = setInterval(() => {
        if (S.page !== 'server' || S.flow || S.rebind || dialogOpen() || document.hidden) return;
        refresh();
      }, POLL_MS);
    },
  };

  /* ---------- 操作记录 ---------- */
  const audit = {
    load: () => api('GET', `audit?page=${S.auditPage}&pageSize=${AUDIT_PAGE_SIZE}`),
    view() {
      const d = S.data || { items: [], page: 1, pageSize: AUDIT_PAGE_SIZE, total: 0 };
      const pages = Math.max(1, Math.ceil(d.total / d.pageSize));
      return `
        <div class="ph"><h1>操作记录</h1><div class="tools pager">
          <button class="btn sm" type="button" id="aPrev" ${d.page <= 1 ? 'disabled' : ''}>上一页</button>
          <span class="mono small dim" id="aPage">${d.page} / ${pages}</span>
          <button class="btn sm" type="button" id="aNext" ${d.page >= pages ? 'disabled' : ''}>下一页</button></div></div>
        <section class="panel">${d.items.length ? `<div class="tablewrap"><table class="ledger"><thead><tr><th>时间</th><th>操作</th><th>对象</th></tr></thead><tbody>
          ${d.items.map(a => `<tr><td class="mono small nw">${fmtFull(a.at)}</td><td class="nw">${esc(AUDIT[a.action] || a.action)}</td><td class="dim">${esc(auditTarget(a.action, a.target))}</td></tr>`).join('')}
        </tbody></table></div>` : '<div class="empty-line">无</div>'}</section>`;
    },
    wire() {
      $('#aPrev').addEventListener('click', () => { S.auditPage--; refresh(); });
      $('#aNext').addEventListener('click', () => { S.auditPage++; refresh(); });
    },
  };

  const P = { home, notice, event, rel, server, audit };

  /* ---------- 登录 ---------- */
  function showLogin(message) {
    stopPolling(); closeDialog();
    S.seq++; S.ov = null; S.srv = null; S.data = null; S.flow = null;
    $('#app').hidden = true;
    $('#login').hidden = false;
    $('#lPw').value = '';
    $('#lErr').textContent = message || '';
    $('#lPw').focus();
  }

  function showApp() {
    $('#login').hidden = true;
    $('#app').hidden = false;
    go((location.hash || '#home').slice(1));
  }

  $('#loginForm').addEventListener('submit', async e => {
    e.preventDefault();
    const btn = $('#lOk');
    $('#lErr').textContent = '';
    btn.disabled = true;
    try {
      await api('POST', 'session', { password: $('#lPw').value });
      showApp();
    } catch (err) {
      $('#lErr').textContent = err.code === 'admin_not_initialized' ? NOT_INITIALIZED
        : err.code === 'invalid_credentials' ? '密码错误'
          : err.status === 429 ? '尝试过于频繁，请稍后再试'
            : err.message;
      $('#lPw').select();
    } finally {
      btn.disabled = false;
    }
  });

  $('#logout').addEventListener('click', async () => {
    try { await api('DELETE', 'session', {}); } catch (err) { if (!err.handled) { fail(err); return; } }
    showLogin();
  });

  /* ---------- 全局 ---------- */
  document.addEventListener('click', e => {
    const p = e.target.closest('[data-page],[data-go]');
    if (p && $('#app').contains(p)) { go(p.dataset.page || p.dataset.go); }
  });
  document.addEventListener('keydown', e => { if (e.key === 'Escape' && dialogOpen()) closeDialog(); });

  const THEME_KEY = 'dfo-gateway-admin-theme';
  try { const t = localStorage.getItem(THEME_KEY); if (t === 'light' || t === 'dark') document.documentElement.dataset.theme = t; } catch { /* 无法读取时跟随系统 */ }
  $('#theme').addEventListener('click', () => {
    const r = document.documentElement;
    const dark = r.dataset.theme ? r.dataset.theme === 'dark' : matchMedia('(prefers-color-scheme: dark)').matches;
    r.dataset.theme = dark ? 'light' : 'dark';
    try { localStorage.setItem(THEME_KEY, r.dataset.theme); } catch { /* 只影响记忆 */ }
  });

  (async () => {
    let session;
    try {
      session = await api('GET', 'session');
    } catch (err) {
      showLogin(err.message);
      return;
    }
    if (session.authenticated) showApp();
    else showLogin(session.initialized ? '' : NOT_INITIALIZED);
  })();
})();
