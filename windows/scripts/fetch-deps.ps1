# 下载运行所需的第三方文件到 windows\deps\（已存在则跳过，-Force 重新下载）：
#   - scrcpy 官方 Windows 版（v5.0.1，与 Mac 版一致）：取 adb.exe、AdbWin*.dll、scrcpy-server
#   - FFmpeg 8.1 LGPL 动态库（BtbN 构建，含 D3D11VA 硬件解码）：与 FFmpeg.AutoGen 8.1 对应
param([switch]$Force)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$Root = Split-Path -Parent $PSScriptRoot
$Deps = Join-Path $Root 'deps'

$ScrcpyVersion = '5.0.1'   # 必须与 ScrcpySession.ServerVersion 一致
$ScrcpyUrl = "https://github.com/Genymobile/scrcpy/releases/download/v$ScrcpyVersion/scrcpy-win64-v$ScrcpyVersion.zip"
$FFmpegUrl = 'https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-n8.1-latest-win64-lgpl-shared-8.1.zip'
$FFmpegMajor = 62          # avcodec-62.dll = FFmpeg 8.x

# 首次下载后会打印 SHA-256；填到这里以后每次都会校验（scrcpy 的发布页也列出了官方哈希）
$ScrcpySha256 = 'b12a2c4ee8be317422451fc7dcf8ee20a71b5ea7ef9ad73ddd825a25316227a5'

function Get-Zip([string]$Url, [string]$Name) {
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ("am-" + [Guid]::NewGuid())
    New-Item -ItemType Directory $tmp | Out-Null
    $zip = Join-Path $tmp $Name
    Write-Host "下载 $Url"
    Invoke-WebRequest -Uri $Url -OutFile $zip -UseBasicParsing
    $hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host "  SHA-256: $hash"
    Expand-Archive $zip -DestinationPath (Join-Path $tmp 'x')
    return @{ Dir = (Join-Path $tmp 'x'); Hash = $hash; Tmp = $tmp }
}

New-Item -ItemType Directory -Force $Deps | Out-Null

# --- scrcpy（adb + 服务端） ---
$adbDir = Join-Path $Deps 'adb'
$server = Join-Path $Deps 'scrcpy-server'
if ($Force -or -not (Test-Path (Join-Path $adbDir 'adb.exe')) -or -not (Test-Path $server)) {
    $z = Get-Zip $ScrcpyUrl "scrcpy.zip"
    if ($ScrcpySha256 -and $z.Hash -ne $ScrcpySha256) { throw "scrcpy 压缩包校验失败（期望 $ScrcpySha256）" }
    $src = Get-ChildItem $z.Dir -Directory | Select-Object -First 1
    if (-not $src) { $src = Get-Item $z.Dir }
    Remove-Item -Recurse -Force $adbDir -ErrorAction SilentlyContinue
    New-Item -ItemType Directory $adbDir | Out-Null
    foreach ($f in 'adb.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll') {
        Copy-Item (Join-Path $src.FullName $f) $adbDir
    }
    Copy-Item (Join-Path $src.FullName 'scrcpy-server') $server -Force
    Remove-Item -Recurse -Force $z.Tmp
}

# --- FFmpeg ---
$ffDir = Join-Path $Deps 'ffmpeg'
if ($Force -or -not (Test-Path (Join-Path $ffDir "avcodec-$FFmpegMajor.dll"))) {
    $z = Get-Zip $FFmpegUrl "ffmpeg.zip"
    $bin = Get-ChildItem $z.Dir -Recurse -Directory -Filter bin | Select-Object -First 1
    Remove-Item -Recurse -Force $ffDir -ErrorAction SilentlyContinue
    New-Item -ItemType Directory $ffDir | Out-Null
    Copy-Item (Join-Path $bin.FullName '*.dll') $ffDir
    $license = Get-ChildItem $z.Dir -Recurse -File -Filter 'LICENSE*' | Select-Object -First 1
    if ($license) { Copy-Item $license.FullName (Join-Path $ffDir 'FFmpeg-LICENSE.txt') }
    Remove-Item -Recurse -Force $z.Tmp
    if (-not (Test-Path (Join-Path $ffDir "avcodec-$FFmpegMajor.dll"))) {
        throw "下载的 FFmpeg 不是 8.x（没有 avcodec-$FFmpegMajor.dll），与 FFmpeg.AutoGen 8.1 不匹配"
    }
}

Write-Host "依赖已就绪：$Deps"
