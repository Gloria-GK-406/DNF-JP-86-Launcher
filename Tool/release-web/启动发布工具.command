#!/bin/bash
# 游戏内容发布工具的 macOS 启动脚本：在访达里双击即可（会打开"终端"运行）。
# 也可以在终端里执行：bash 启动发布工具.command [--port 端口] [--no-open]
# 首次使用如果提示"无法打开"，在访达里右键 → 打开，或执行：chmod +x 启动发布工具.command
#
# 从访达启动时 PATH 往往不含 Homebrew、nvm 等安装的 node，这里依次查找常见位置。

cd "$(dirname "$0")" || exit 1

pause_and_exit() {
  echo
  read -r -p "按回车键关闭窗口" _
  exit "$1"
}

find_node() {
  if command -v node >/dev/null 2>&1; then
    command -v node
    return 0
  fi
  # nvm：加载后用默认版本
  if [ -s "$HOME/.nvm/nvm.sh" ]; then
    # shellcheck disable=SC1091
    . "$HOME/.nvm/nvm.sh" >/dev/null 2>&1
    if command -v node >/dev/null 2>&1; then
      command -v node
      return 0
    fi
  fi
  local candidate
  for candidate in \
    /opt/homebrew/bin/node \
    /usr/local/bin/node \
    "$HOME/.volta/bin/node" \
    "$HOME/.local/share/fnm/aliases/default/bin/node" \
    "$HOME/Library/Application Support/fnm/aliases/default/bin/node" \
    "$HOME"/.nvm/versions/node/*/bin/node; do
    if [ -x "$candidate" ]; then
      echo "$candidate"
      return 0
    fi
  done
  return 1
}

NODE="$(find_node)"
if [ -z "$NODE" ]; then
  echo "没有找到 Node.js。请安装 Node.js 22.15 或更高版本：https://nodejs.org/ （或 brew install node）"
  pause_and_exit 1
fi

VERSION="$("$NODE" -p 'process.versions.node')"
MAJOR="${VERSION%%.*}"
MINOR="${VERSION#*.}"
MINOR="${MINOR%%.*}"
if [ "$MAJOR" -lt 22 ] || { [ "$MAJOR" -eq 22 ] && [ "$MINOR" -lt 15 ]; }; then
  echo "Node.js 版本过低（$NODE，$VERSION），需要 22.15 或更高版本。"
  pause_and_exit 1
fi

echo "使用 Node.js $VERSION（$NODE）"
"$NODE" server.js "$@"
STATUS=$?
if [ "$STATUS" -ne 0 ]; then
  pause_and_exit "$STATUS"
fi
