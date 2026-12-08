import Foundation

extension Notification.Name {
    /// 画质/分辨率类设置改变，需要重建会话
    static let mirrorSettingsChanged = Notification.Name("mirrorSettingsChanged")
}

/// 用户偏好（UserDefaults）。键名与设置窗口里的 @AppStorage 一致。
enum Settings {
    private static let d = UserDefaults.standard

    enum Key {
        static let mode = "mode"
        static let startApp = "startApp"
        static let codec = "codec"
        static let bitRateMbps = "bitRateMbps"
        static let maxFps = "maxFps"
        static let uiScale = "uiScale"
        static let largeScale = "largeScale"
        static let mirrorMaxSize = "mirrorMaxSize"
        static let imePolicy = "imePolicy"
        static let lastSerial = "lastSerial"
        static let lastDeviceName = "lastDeviceName"
        static let scrollSpeed = "scrollSpeed"
        static let showNotifications = "showNotifications"
        static let settingsPane = "settingsPane"
    }

    static func registerDefaults() {
        d.register(defaults: [
            Key.mode: ScrcpySession.Mode.virtualDisplay.rawValue,
            Key.startApp: "com.tencent.mm",
            Key.codec: "h265",
            Key.bitRateMbps: 16,
            Key.maxFps: 60,
            Key.uiScale: 1.0,
            Key.largeScale: 0.6,
            Key.mirrorMaxSize: 0,
            Key.imePolicy: "hide",
            Key.scrollSpeed: 1.0,
            Key.showNotifications: true,
        ])
    }

    static var mode: ScrcpySession.Mode {
        get { ScrcpySession.Mode(rawValue: d.string(forKey: Key.mode) ?? "") ?? .virtualDisplay }
        set { d.set(newValue.rawValue, forKey: Key.mode) }
    }

    /// 虚拟屏模式连接后自动打开的 App，默认微信
    static var startApp: String { d.string(forKey: Key.startApp) ?? "" }

    static var codec: VideoCodec {
        get { d.string(forKey: Key.codec) == "h264" ? .h264 : .h265 }
        set { d.set(newValue.serverName, forKey: Key.codec) }
    }

    static var bitRate: Int { max(1, d.integer(forKey: Key.bitRateMbps)) * 1_000_000 }
    static var maxFps: Int { max(10, d.integer(forKey: Key.maxFps)) }

    /// 锁屏模式界面缩放：1.0 表示 1pt = 1dp
    static var uiScale: Double { d.double(forKey: Key.uiScale) }
    /// 大屏模式界面缩放：越小越接近平板/桌面布局（< 0.75 时一般会进入平板布局）
    static var largeScale: Double { d.double(forKey: Key.largeScale) }
    /// 完全镜像时的最长边上限（0 = 原始分辨率）
    static var mirrorMaxSize: Int { d.integer(forKey: Key.mirrorMaxSize) }

    /// 虚拟屏上的输入法策略：hide（不弹手机软键盘）/ local / fallback
    static var imePolicy: String { d.string(forKey: Key.imePolicy) ?? "hide" }

    /// 触控板滚动速度倍率
    static var scrollSpeed: Double { max(0.25, d.double(forKey: Key.scrollSpeed)) }
    /// 是否在 Mac 上显示手机通知
    static var showNotifications: Bool { d.bool(forKey: Key.showNotifications) }

    /// 上次连接的设备名（未连接时作为窗口标题）
    static var lastDeviceName: String? {
        get { d.string(forKey: Key.lastDeviceName) }
        set { d.set(newValue, forKey: Key.lastDeviceName) }
    }

    static var lastSerial: String? {
        get { d.string(forKey: Key.lastSerial) }
        set { d.set(newValue, forKey: Key.lastSerial) }
    }
}
