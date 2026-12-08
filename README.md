# Android Mirror

在电脑上镜像并操作安卓手机，体验类似 iPhone 镜像。通过 Wi-Fi 无线连接，基于 [scrcpy](https://github.com/Genymobile/scrcpy) 协议实现。

- **锁屏模式**（默认）：手机保持锁屏，App 在独立的虚拟屏幕里运行，窗口多大画面就多大
- **完全镜像**：和手机屏幕一模一样
- **大屏模式**：用平板布局打开 App
- 返回 / 桌面 / 后台三键、剪贴板同步、拖文件到手机、手机通知转发到电脑

在 Unihertz Titan 2（Android 16）上开发和测试。

## 下载

到 [Releases](../../releases/latest) 下载：

| 文件 | 说明 |
|---|---|
| `Android-Mirror-macOS-arm64.zip` | Mac 版（Apple 芯片，macOS 14 以上） |
| `Android-Mirror-Windows-x64.zip` | Windows 版（Windows 11，Intel / AMD） |
| `Mirror-Assistant.apk` | 手机端伴生 App「Mirror 助手」（电脑端连上后也会自动安装） |

### Mac

1. 安装 adb：`brew install android-platform-tools`
2. 解压后把 **Android Mirror.app** 拖进「应用程序」
3. App 没有经过 Apple 公证，第一次打开前在终端运行：
   `xattr -dr com.apple.quarantine "/Applications/Android Mirror.app"`

### Windows

解压到任意位置，运行 `Android Mirror.exe`。adb、FFmpeg 都已包含在内，不需要另外安装。

> Windows 版目前是预览版，由 GitHub Actions 自动编译，还没有在真机上完整测试。

### 手机

1. 打开「开发者选项 → 无线调试」
2. 在电脑端扫码配对（或用配对码）
3. 连上后电脑端会自动安装 Mirror 助手，用于通知转发等功能

## 已知问题

锁屏模式下，Android 16 不允许虚拟屏幕里的 App 读取剪贴板，所以通过粘贴方式输入的中文打不上去（英文和数字正常）。完全镜像模式不受影响。

## 目录

| 目录 | 内容 |
|---|---|
| `mac/` | Mac 版（Swift / AppKit + SwiftUI），`scripts/install.sh` 编译并安装 |
| `windows/` | Windows 版（C# / WinUI 3），见 [windows/README.md](windows/README.md) |
| `android-companion/` | Mirror 助手（Java，不依赖 Gradle），`build.sh` 编译 |

## 许可证

[MIT](LICENSE)。发布包里随附的第三方组件遵循各自的许可证，见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
