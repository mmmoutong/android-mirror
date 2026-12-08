#!/bin/zsh
# 不用 Gradle，直接用 SDK 构建工具编译伴生 App：aapt2 → javac → d8 → zipalign → apksigner
# 需要：JDK 17、platforms;android-35、build-tools;35.0.0
set -euo pipefail

ROOT="${0:A:h}"
SDK="${ANDROID_HOME:-/opt/homebrew/share/android-commandlinetools}"
BT="$SDK/build-tools/35.0.0"
PLATFORM="$SDK/platforms/android-35/android.jar"
export JAVA_HOME="${JAVA_HOME:-/opt/homebrew/opt/openjdk@17}"
JAVAC="$JAVA_HOME/bin/javac"
KEYTOOL="$JAVA_HOME/bin/keytool"
# 桌面在 iCloud 同步目录里，中间产物放到 Caches
OUT="$HOME/Library/Caches/AndroidMirror/companion"
APK="$ROOT/dist/companion.apk"
KEYSTORE="$ROOT/debug.keystore"

for f in "$BT/aapt2" "$PLATFORM" "$JAVAC"; do
  [[ -e "$f" ]] || { echo "缺少 $f，请先安装 JDK 17 与 Android SDK 组件（见 README）" >&2; exit 1; }
done

VERSION_CODE=$(sed -nE 's/.*VERSION_CODE = ([0-9]+);.*/\1/p' "$ROOT/src/local/androidmirror/companion/BuildInfo.java")
VERSION_NAME=$(sed -nE 's/.*VERSION_NAME = "([^"]+)";.*/\1/p' "$ROOT/src/local/androidmirror/companion/BuildInfo.java")

rm -rf "$OUT" && mkdir -p "$OUT/gen" "$OUT/classes" "$OUT/dex" "$ROOT/dist"

"$BT/aapt2" compile --dir "$ROOT/res" -o "$OUT/res.zip"
"$BT/aapt2" link -I "$PLATFORM" --manifest "$ROOT/AndroidManifest.xml" \
  --min-sdk-version 30 --target-sdk-version 35 \
  --version-code "$VERSION_CODE" --version-name "$VERSION_NAME" \
  --java "$OUT/gen" -o "$OUT/unaligned.apk" "$OUT/res.zip"

# 路径里有空格（Android Mirror），用按行切分的数组传文件列表
SOURCES=("${(@f)$(find "$ROOT/src" "$OUT/gen" -name '*.java')}")
"$JAVAC" --release 11 -encoding UTF-8 -Xlint:-options -classpath "$PLATFORM" -d "$OUT/classes" "${SOURCES[@]}"

CLASSES=("${(@f)$(find "$OUT/classes" -name '*.class')}")
"$BT/d8" --release --min-api 30 --lib "$PLATFORM" --output "$OUT/dex" "${CLASSES[@]}"
(cd "$OUT/dex" && zip -q -u "$OUT/unaligned.apk" classes.dex)

"$BT/zipalign" -f -p 4 "$OUT/unaligned.apk" "$OUT/aligned.apk"

if [[ ! -f "$KEYSTORE" ]]; then
  "$KEYTOOL" -genkeypair -keystore "$KEYSTORE" -storepass android -keypass android -alias mirror \
    -keyalg RSA -keysize 2048 -validity 10000 -dname "CN=Android Mirror Companion" >/dev/null
fi
"$BT/apksigner" sign --ks "$KEYSTORE" --ks-pass pass:android --key-pass pass:android \
  --out "$APK" "$OUT/aligned.apk"

echo "已生成：$APK（versionCode $VERSION_CODE）"
