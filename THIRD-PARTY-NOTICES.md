# 第三方组件

发布包里带有以下第三方组件，它们各自遵循自己的许可证：

| 组件 | 用在哪里 | 许可证 |
|---|---|---|
| [scrcpy](https://github.com/Genymobile/scrcpy) 服务端（scrcpy-server 5.0.1） | Mac 版、Windows 版 | Apache License 2.0 |
| [Android SDK Platform-Tools](https://developer.android.com/tools/releases/platform-tools)（adb，取自 scrcpy 的 Windows 发布包） | Windows 版 | Apache License 2.0 |
| [FFmpeg](https://ffmpeg.org) 8.1（[BtbN 的 LGPL 共享库构建](https://github.com/BtbN/FFmpeg-Builds)） | Windows 版 | LGPL 2.1 或更高版本 |
| [Windows App SDK](https://github.com/microsoft/WindowsAppSDK) | Windows 版 | MIT |
| [Windows Community Toolkit](https://github.com/CommunityToolkit/Windows) | Windows 版 | MIT |
| [H.NotifyIcon](https://github.com/HavenDV/H.NotifyIcon) | Windows 版 | MIT |
| [FFmpeg.AutoGen](https://github.com/Ruslan-B/FFmpeg.AutoGen) | Windows 版 | LGPL 3.0 |
| [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows) | Windows 版 | MIT |
| [QRCoder](https://github.com/codebude/QRCoder) | Windows 版 | MIT |

FFmpeg 以独立的 DLL 形式随附在 `ffmpeg\` 文件夹里，可以自行替换成其他兼容的 LGPL 构建。
