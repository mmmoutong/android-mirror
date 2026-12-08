#!/bin/zsh
# 打包并安装到「应用程序」：scripts/install.sh
set -euo pipefail
ROOT="${0:A:h:h}"
SRC="$HOME/Library/Caches/AndroidMirror/Android Mirror.app"
DEST="/Applications/Android Mirror.app"

"$ROOT/scripts/bundle.sh" release

# 正在运行就先退出
if pgrep -x AndroidMirror >/dev/null; then
  osascript -e 'tell application id "local.androidmirror" to quit' 2>/dev/null || pkill -x AndroidMirror || true
  sleep 1
fi

rm -rf "$DEST"
ditto "$SRC" "$DEST"
xattr -cr "$DEST"
codesign --verify --deep "$DEST"
echo "已安装到：$DEST"
open "$DEST"
