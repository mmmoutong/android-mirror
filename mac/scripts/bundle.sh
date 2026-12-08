#!/bin/zsh
# 构建并打包 AndroidMirror.app（只需 Command Line Tools，无需 Xcode）
# 用法：scripts/bundle.sh [debug|release]
set -euo pipefail

CONFIG="${1:-release}"
ROOT="${0:A:h:h}"
# 桌面在 iCloud 同步目录里，构建缓存放到 ~/Library/Caches 避免同步和 I/O 错误
CACHE="$HOME/Library/Caches/AndroidMirror"
SCRATCH="$CACHE/build"
# 打好的 App 也放在 Caches：项目目录里只留源码，安装用 scripts/install.sh
APP="$CACHE/Android Mirror.app"
SERVER_VERSION="5.0.1"   # 必须与 ScrcpySession.serverVersion 一致
SERVER_SRC="${SCRCPY_SERVER:-/opt/homebrew/share/scrcpy/scrcpy-server}"

cd "$ROOT"
swift build -c "$CONFIG" --scratch-path "$SCRATCH"
BIN="$(swift build -c "$CONFIG" --scratch-path "$SCRATCH" --show-bin-path)/AndroidMirror"

if [[ ! -f "$SERVER_SRC" ]]; then
  echo "找不到 scrcpy-server（$SERVER_SRC）。请先运行：brew install scrcpy" >&2
  exit 1
fi
if command -v scrcpy >/dev/null; then
  INSTALLED="$(scrcpy --version 2>/dev/null | head -1 | awk '{print $2}')"
  if [[ "$INSTALLED" != "$SERVER_VERSION" ]]; then
    echo "scrcpy 版本是 $INSTALLED，但 App 按 $SERVER_VERSION 的协议实现。" >&2
    echo "请安装 $SERVER_VERSION，或核对协议后更新 ScrcpySession.serverVersion 和本脚本。" >&2
    exit 1
  fi
fi

rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "$BIN" "$APP/Contents/MacOS/AndroidMirror"
cp "$SERVER_SRC" "$APP/Contents/Resources/scrcpy-server"

# App 图标（生成一次后缓存）
ICON_CACHE="$CACHE/AppIcon.icns"
if [[ ! -f "$ICON_CACHE" || "$ROOT/scripts/make-icon.swift" -nt "$ICON_CACHE" ]]; then
  ICONSET="$CACHE/AppIcon.iconset"
  rm -rf "$ICONSET"
  swift "$ROOT/scripts/make-icon.swift" "$ICONSET" >/dev/null
  iconutil -c icns "$ICONSET" -o "$ICON_CACHE"
  rm -rf "$ICONSET"
fi
cp "$ICON_CACHE" "$APP/Contents/Resources/AppIcon.icns"

# 手机伴生 App（需要 JDK 与 Android SDK；没装时跳过，镜像功能不受影响）
COMPANION="$ROOT/../android-companion"
if "$COMPANION/build.sh" >/dev/null 2>&1; then
  cp "$COMPANION/dist/companion.apk" "$APP/Contents/Resources/companion.apk"
  sed -nE 's/.*VERSION_CODE = ([0-9]+);.*/\1/p' "$COMPANION/src/local/androidmirror/companion/BuildInfo.java" \
    > "$APP/Contents/Resources/companion.version"
  echo "已打包伴生 App"
else
  echo "警告：伴生 App 编译失败或缺少 Android SDK，本次不打包（运行 $COMPANION/build.sh 查看原因）" >&2
fi

cat > "$APP/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key><string>local.androidmirror</string>
  <key>CFBundleName</key><string>Android Mirror</string>
  <key>CFBundleDisplayName</key><string>Android Mirror</string>
  <key>CFBundleExecutable</key><string>AndroidMirror</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.utilities</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>0.1</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>LSMinimumSystemVersion</key><string>14.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSPrincipalClass</key><string>NSApplication</string>
  <key>NSLocalNetworkUsageDescription</key><string>用于在局域网中发现并配对你的安卓手机。</string>
  <key>NSBonjourServices</key>
  <array>
    <string>_adb-tls-pairing._tcp</string>
    <string>_adb-tls-connect._tcp</string>
  </array>
</dict>
</plist>
EOF

# 桌面在 iCloud 里，文件会带上扩展属性，codesign 会拒绝签名，先清掉
xattr -cr "$APP"
codesign --force --deep --sign - --identifier local.androidmirror "$APP"
echo "已生成：$APP"
