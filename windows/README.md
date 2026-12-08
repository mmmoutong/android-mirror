# Android Mirror for Windows

Android Mirror 的 Windows 版：在 Windows 11 上镜像和控制安卓手机。
功能与 Mac 版一致，界面按微软的 Windows 应用设计规范（Fluent）设计，用 WinUI 3 实现。

## 构建和安装

需要：Windows 11（x64）、[.NET 10 SDK](https://dotnet.microsoft.com/download)、第一次构建时能上网（下载 NuGet 包和下面的依赖）。

```powershell
winget install Microsoft.DotNet.SDK.10
```

把整个 `Android Mirror` 文件夹拷到 Windows 上（需要其中的 `android-companion\dist\companion.apk`，Mirror 助手只在 Mac 上编译），然后在该文件夹里运行：

```powershell
powershell -ExecutionPolicy Bypass -File windows\scripts\install.ps1
```

脚本会：

1. `fetch-deps.ps1`：下载 scrcpy 5.0.1 官方 Windows 版（取 `adb.exe` 和 `scrcpy-server`）和 FFmpeg 7.1 LGPL 动态库，放到 `windows\deps\`；
2. `build.ps1`：`dotnet publish` 成 `windows\dist\Android Mirror\`，并把 adb、FFmpeg、scrcpy-server、Mirror 助手复制进去；
3. 复制到 `%LOCALAPPDATA%\Programs\Android Mirror`，在开始菜单创建快捷方式并启动。

只编译不安装：`windows\scripts\build.ps1`。协议自测（任何系统都能跑）：`dotnet test windows\tests\AndroidMirror.Protocol.Tests`。

## 使用

| 操作 | 方式 |
|---|---|
| 点按 / 拖动 | 鼠标左键；触摸屏可以多指 |
| 返回 | 右键、Esc、Alt+←，或画面底部的悬浮条 |
| 桌面 / 后台 | 中键或 Alt+H / Alt+R |
| 滚动 / 缩放 | 滚轮、触控板；Ctrl+滚轮或双指捏合 = 缩放 |
| 打字 | 直接用 Windows 输入法打字 |
| 复制、粘贴、全选、撤销 | Ctrl+C / V / A / Z，作用在手机上 |
| 切换模式 | 标题栏中间，或 Ctrl+1 / 2 / 3 |
| 设置 | 标题栏右侧齿轮，或 Ctrl+, |
| 全屏 | F11 |
| 传文件 | 把文件拖进窗口：图片视频进相册，APK 直接安装，其他放到「下载」 |

关闭窗口会断开连接，App 留在通知区域继续转发手机通知；右键通知区域图标可以退出。
不想留在后台，可以在设置里关掉「关闭窗口后继续在后台运行」。

**已知问题**：锁屏模式和大屏模式下暂时打不了中文（英文和数字正常）。Android 16 不允许虚拟屏上的 App 读剪贴板，而中文目前借剪贴板粘贴上屏。完全镜像模式不受影响。修复方案和 Mac 版一起做。

## 代码结构

```
src/AndroidMirror.Core/   与界面无关（可在 Mac 上做编译检查）
  Device/      adb 封装、设备轮询、无线配对、Mirror 助手安装、设备信息
  Protocol/    scrcpy 5.0.1 控制消息 / 设备消息 / 视频流解析（与 Mac 版逐字节一致）
  Session/     一次镜像会话（推送并启动 scrcpy-server，video + control 两条连接）
  Media/       FFmpeg 解码（优先 D3D11VA 硬件解码）+ D3D11 VideoProcessor 绘制到 SwapChainPanel
  Features/    通知通道（端口 27200）、拖文件
  Settings/    设置（%LOCALAPPDATA%\AndroidMirror\settings.json）
src/AndroidMirror/        WinUI 3 界面
  MainWindow   Mica 窗口、自定义标题栏（设备名、模式切换、设置）、会话管理、窗口尺寸
  Input/       鼠标、触摸、滚轮、键盘、输入法、拖放 → 控制消息
  UI/          状态卡片、配对、安卓三键悬浮条、设置页
  Features/    剪贴板同步、Windows 通知、通知区域图标
tests/                    协议自测（期望值由 Mac 版代码生成）
```
