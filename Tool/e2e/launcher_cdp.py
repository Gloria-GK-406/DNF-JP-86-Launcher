# -*- coding: utf-8 -*-
"""启动器界面的 CDP 驱动（e2e 用，见 Document/LauncherV2-E2E.md 1.8 节）。

启动器要用 Start-E2eLauncher -CdpPort <端口> 启动（打开 WebView2 远程调试端口）。
每次调用都重新从 /json/list 取页面，进程重启（自更新、回退）后不用额外处理。

用法（Python 3，需要 websocket-client）：
  python Tool/e2e/launcher_cdp.py [--port 9333] <命令> [参数]

命令：
  wait-page [--timeout 30]               等页面出现（/json/list 有 https://0.0.0.1/ 或 0.0.0.0 的页面，且已渲染出 .bar）
  state                                  输出界面状态（JSON）
  wait-stable [--timeout 30]             等进度区标题不再是"正在检查更新""正在连接服务器"，输出状态
  wait-title <正则> [--timeout 60]        等进度区标题匹配正则，输出状态
  wait-js <JS 表达式> [--timeout 60]      等表达式为真，输出状态
  watch <秒> [--interval 0.5]            按间隔采样状态，每次变化输出一行 JSON（带相对时间）
  click <选择器> [--text 文字]            点击第一个匹配的元素（给 --text 时取文字包含它的元素）；元素不存在或禁用时报错
  input <选择器> <值>                     设置输入框的值并触发 input 事件
  nav <首页|更新日志|设置>                 切换顶部导航
  shot <文件>                            截图（扩展名 .jpg 时为 JPEG 质量 85，否则 PNG）
  eval <JS 表达式>                        执行并输出结果
  observe                                在页面里装一个 MutationObserver，记录进度区与横幅的每次变化（清空旧记录）
  log                                    输出 observe 以来的记录（t 为毫秒）
退出码：0 成功；1 断言或超时失败；2 连接失败。
"""
import argparse
import base64
import json
import re
import sys
import time
import urllib.request

import websocket

STATE_JS = r"""
(() => {
  const q = s => document.querySelector(s);
  const qa = s => Array.from(document.querySelectorAll(s));
  const text = el => el ? el.textContent.replace(/\s+/g, ' ').trim() : null;
  const srv = q('.srv');
  const primary = q('.bar .go .primary');
  const banner = q('.banner');
  const acct = q('.acct');
  const nav = qa('.top .nav button').find(b => b.getAttribute('aria-current') === 'true');
  const setNav = qa('.set nav button').find(b => b.getAttribute('aria-current') === 'true');
  return {
    view: text(nav),
    server: srv ? { label: text(q('.srv span')), s: srv.getAttribute('data-s'), title: srv.getAttribute('title') } : null,
    title: text(q('.bar .pl b')),
    meta: qa('.bar .pl .meta span').map(text),
    sub: qa('.bar .sub span').map(el => ({ text: text(el), cls: el.className || null })),
    retry: !!q('.bar .sub button'),
    primary: primary ? { text: text(primary), disabled: primary.disabled } : null,
    hint: text(q('.bar .hint')),
    banner: banner ? { text: text(banner), actions: qa('.banner .act').map(b => ({ text: text(b), disabled: b.disabled })), close: !!q('.banner .close, .banner [aria-label="关闭"]') } : null,
    menu: qa('.menu [role=menuitem]').map(b => ({ text: text(b), disabled: b.disabled })),
    account: acct ? {
      signedIn: !!q('.acct .who'),
      who: text(q('.acct .who b')),
      whoNote: text(q('.acct .who small')),
      form: text(q('.acct h2')),
      loginButton: q('.acct button.login') ? { text: text(q('.acct button.login')), disabled: q('.acct button.login').disabled } : null,
      links: qa('.acct .linkbtn').map(b => ({ text: text(b), disabled: b.disabled })),
      notice: text(q('.acct .notice')),
      error: qa('.acct .err').map(text)
    } : null,
    news: q('.news') ? {
      slides: qa('.news .carousel .slide').map(text),
      tabs: qa('.news .feed .tabs [role=tab]').map(b => ({ text: text(b), selected: b.getAttribute('aria-selected') === 'true' })),
      items: qa('.news .feed li').map(text)
    } : null,
    changelog: q('.sheet.log') ? {
      versions: qa('.sheet.log .vers button').map(b => ({ text: text(b), selected: b.getAttribute('aria-selected') === 'true' })),
      detailTitle: text(q('.sheet.log .detail h2')),
      notes: q('.sheet.log .detail .notes') ? q('.sheet.log .detail .notes').textContent : null,
      empty: text(q('.sheet.log .empty'))
    } : null,
    settings: q('.sheet.set') ? {
      tab: text(setNav),
      fields: qa('.sheet.set .f').map(f => ({
        label: text(f.querySelector(':scope > span')),
        value: text(f.querySelector(':scope > div')),
        pressed: Array.from(f.querySelectorAll('.seg button')).filter(b => b.getAttribute('aria-pressed') === 'true').map(text),
        buttons: Array.from(f.querySelectorAll('button')).map(b => ({ text: text(b), disabled: b.disabled }))
      }))
    } : null
  };
})()
"""

BUSY_TITLES = ("正在检查更新", "正在连接服务器")

# 采样会漏掉很短的状态（例如几十毫秒的"正在检查文件"），observe 在页面内同步记录每次 DOM 变化。
OBSERVE_JS = r"""
(() => {
  const text = el => el ? el.textContent.replace(/\s+/g, ' ').trim() : null;
  const snap = () => ({
    t: Math.round(performance.now() - window.__e2eStart),
    title: text(document.querySelector('.bar .pl b')),
    meta: Array.from(document.querySelectorAll('.bar .pl .meta span')).map(text),
    sub: Array.from(document.querySelectorAll('.bar .sub span')).map(text),
    primary: text(document.querySelector('.bar .go .primary')),
    banner: text(document.querySelector('.banner'))
  });
  if (window.__e2eObserver) window.__e2eObserver.disconnect();
  window.__e2eStart = performance.now();
  window.__e2eLog = [];
  let last = null;
  const record = () => {
    const s = snap();
    const key = JSON.stringify({ ...s, t: 0 });
    if (key !== last) { last = key; window.__e2eLog.push(s); }
  };
  window.__e2eObserver = new MutationObserver(record);
  window.__e2eObserver.observe(document.body, { subtree: true, childList: true, characterData: true, attributes: true });
  record();
  return 'observing';
})()
"""


class CdpError(Exception):
    pass


def find_page(port):
    with urllib.request.urlopen("http://127.0.0.1:%d/json/list" % port, timeout=3) as response:
        pages = json.loads(response.read().decode("utf-8"))
    for page in pages:
        if page.get("type") == "page" and re.match(r"https://0\.0\.0\.[01]/", page.get("url", "")):
            return page["webSocketDebuggerUrl"]
    raise CdpError("没有找到启动器页面：%s" % [p.get("url") for p in pages])


class Session:
    def __init__(self, port):
        self.ws = websocket.create_connection(find_page(port), timeout=15, suppress_origin=True)
        self.next_id = 0

    def close(self):
        try:
            self.ws.close()
        except Exception:
            pass

    def call(self, method, params=None):
        self.next_id += 1
        message_id = self.next_id
        self.ws.send(json.dumps({"id": message_id, "method": method, "params": params or {}}))
        while True:
            message = json.loads(self.ws.recv())
            if message.get("id") == message_id:
                if "error" in message:
                    raise CdpError("%s 失败：%s" % (method, message["error"]))
                return message.get("result", {})

    def evaluate(self, expression):
        result = self.call("Runtime.evaluate", {"expression": expression, "returnByValue": True, "awaitPromise": True})
        if "exceptionDetails" in result:
            raise CdpError("脚本异常：%s" % json.dumps(result["exceptionDetails"], ensure_ascii=False))
        return result.get("result", {}).get("value")

    def state(self):
        return self.evaluate(STATE_JS)


def with_session(port, action, retry_seconds=0):
    deadline = time.time() + retry_seconds
    while True:
        try:
            session = Session(port)
        except Exception as error:  # 端口未开、页面未就绪
            if time.time() >= deadline:
                raise CdpError("连接 CDP 失败：%s" % error)
            time.sleep(0.5)
            continue
        try:
            return action(session)
        finally:
            session.close()


def dump(value):
    sys.stdout.write(json.dumps(value, ensure_ascii=False, indent=1) + "\n")
    sys.stdout.flush()


def wait_for(port, predicate, timeout, what):
    deadline = time.time() + timeout
    last = None
    while time.time() < deadline:
        try:
            last = with_session(port, lambda s: s.state())
            if last is not None and predicate(last):
                return last
        except CdpError:
            pass
        time.sleep(0.3)
    dump(last)
    raise CdpError("等待超时（%s 秒）：%s" % (timeout, what))


def js_string(value):
    return json.dumps(value, ensure_ascii=False)


def click_js(selector, text):
    return """
(() => {
  const all = Array.from(document.querySelectorAll(%s));
  const want = %s;
  const el = want === null ? all[0] : all.find(e => e.textContent.replace(/\\s+/g, ' ').includes(want));
  if (!el) return 'missing';
  if (el.disabled) return 'disabled';
  el.click();
  return 'clicked';
})()
""" % (js_string(selector), js_string(text))


def main():
    parser = argparse.ArgumentParser(description="启动器界面 CDP 驱动")
    parser.add_argument("--port", type=int, default=9333)
    sub = parser.add_subparsers(dest="command", required=True)
    p = sub.add_parser("wait-page"); p.add_argument("--timeout", type=float, default=30)
    sub.add_parser("state")
    p = sub.add_parser("wait-stable"); p.add_argument("--timeout", type=float, default=30)
    p = sub.add_parser("wait-title"); p.add_argument("pattern"); p.add_argument("--timeout", type=float, default=60)
    p = sub.add_parser("wait-js"); p.add_argument("expression"); p.add_argument("--timeout", type=float, default=60)
    p = sub.add_parser("watch"); p.add_argument("seconds", type=float); p.add_argument("--interval", type=float, default=0.5)
    p = sub.add_parser("click"); p.add_argument("selector"); p.add_argument("--text")
    p = sub.add_parser("input"); p.add_argument("selector"); p.add_argument("value")
    p = sub.add_parser("nav"); p.add_argument("name")
    p = sub.add_parser("shot"); p.add_argument("file")
    p = sub.add_parser("eval"); p.add_argument("expression")
    sub.add_parser("observe")
    sub.add_parser("log")
    args = parser.parse_args()
    port = args.port

    try:
        if args.command == "wait-page":
            state = wait_for(port, lambda s: s.get("title") is not None, args.timeout, "页面出现")
            dump(state)
        elif args.command == "state":
            dump(with_session(port, lambda s: s.state()))
        elif args.command == "wait-stable":
            dump(wait_for(port, lambda s: s.get("title") not in BUSY_TITLES and s.get("title") is not None,
                          args.timeout, "界面稳定"))
        elif args.command == "wait-title":
            regex = re.compile(args.pattern)
            dump(wait_for(port, lambda s: s.get("title") is not None and regex.search(s["title"]) is not None,
                          args.timeout, "标题匹配 " + args.pattern))
        elif args.command == "wait-js":
            deadline = time.time() + args.timeout
            while True:
                try:
                    if with_session(port, lambda s: s.evaluate("!!(" + args.expression + ")")):
                        break
                except CdpError:
                    pass
                if time.time() >= deadline:
                    raise CdpError("等待超时：" + args.expression)
                time.sleep(0.3)
            dump(with_session(port, lambda s: s.state()))
        elif args.command == "watch":
            start = time.time()
            last = None
            while time.time() - start < args.seconds:
                try:
                    state = with_session(port, lambda s: s.state())
                except CdpError as error:
                    state = {"error": str(error)}
                key = json.dumps({k: state.get(k) for k in ("title", "meta", "sub", "primary", "banner", "server", "error")},
                                 ensure_ascii=False)
                if key != last:
                    last = key
                    sys.stdout.write(json.dumps({"t": round(time.time() - start, 2), **json.loads(key)}, ensure_ascii=False) + "\n")
                    sys.stdout.flush()
                time.sleep(args.interval)
        elif args.command == "click":
            result = with_session(port, lambda s: s.evaluate(click_js(args.selector, args.text)))
            print(result)
            if result != "clicked":
                return 1
        elif args.command == "input":
            expression = """
(() => {
  const el = document.querySelector(%s);
  if (!el) return 'missing';
  el.value = %s;
  el.dispatchEvent(new Event('input', { bubbles: true }));
  el.dispatchEvent(new Event('change', { bubbles: true }));
  return 'ok';
})()
""" % (js_string(args.selector), js_string(args.value))
            result = with_session(port, lambda s: s.evaluate(expression))
            print(result)
            if result != "ok":
                return 1
        elif args.command == "nav":
            result = with_session(port, lambda s: s.evaluate(click_js(".top .nav button", args.name)))
            print(result)
            if result != "clicked":
                return 1
        elif args.command == "shot":
            def capture(session):
                jpeg = args.file.lower().endswith((".jpg", ".jpeg"))
                params = {"format": "jpeg", "quality": 85} if jpeg else {"format": "png"}
                data = session.call("Page.captureScreenshot", params)["data"]
                with open(args.file, "wb") as output:
                    output.write(base64.b64decode(data))
                return len(data)
            with_session(port, capture)
            print(args.file)
        elif args.command == "observe":
            print(with_session(port, lambda s: s.evaluate(OBSERVE_JS)))
        elif args.command == "log":
            dump(with_session(port, lambda s: s.evaluate("window.__e2eLog || null")))
        elif args.command == "eval":
            dump(with_session(port, lambda s: s.evaluate(args.expression)))
    except CdpError as error:
        sys.stderr.write(str(error) + "\n")
        return 2 if str(error).startswith("连接 CDP 失败") else 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
