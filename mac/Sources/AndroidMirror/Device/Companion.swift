import Foundation

/// 手机伴生 App（Mirror 助手）：自动安装/更新、授权、建立通知通道。
/// 每次有设备连上时执行一次，全部操作都是幂等的。
enum Companion {
    static let package = "local.androidmirror.companion"
    private static var configured = Set<String>()
    private static let queue = DispatchQueue(label: "companion")

    static var apkURL: URL? {
        if let url = Bundle.main.url(forResource: "companion", withExtension: "apk") { return url }
        // 开发时：直接用 android-companion/dist 里的构建产物
        let dev = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("android-companion/dist/companion.apk")
        return FileManager.default.fileExists(atPath: dev.path) ? dev : nil
    }

    static var bundledVersion: Int? {
        if let url = Bundle.main.url(forResource: "companion", withExtension: "version"),
           let text = try? String(contentsOf: url, encoding: .utf8) {
            return Int(text.trimmingCharacters(in: .whitespacesAndNewlines))
        }
        return nil
    }

    /// 对新出现的设备做一次配置（后台执行）。
    static func setupIfNeeded(_ devices: [ADB.Device]) {
        for d in devices where d.state == "device" && !configured.contains(d.serial) {
            configured.insert(d.serial)
            queue.async { setup(serial: d.serial) }
        }
        // 断开的设备下次连上时重新配置（adb reverse 会随连接消失）
        configured = configured.filter { s in devices.contains { $0.serial == s && $0.state == "device" } }
    }

    private static func installedVersion(serial: String) -> Int? {
        guard let out = try? ADB.shell("dumpsys package \(package) | grep versionCode", serial: serial),
              let range = out.range(of: #"versionCode=(\d+)"#, options: .regularExpression) else { return nil }
        return Int(out[range].dropFirst("versionCode=".count))
    }

    private static func setup(serial: String) {
        guard let apk = apkURL else {
            NSLog("[companion] 没有打包伴生 App，跳过")
            return
        }
        let installed = installedVersion(serial: serial)
        let bundled = bundledVersion ?? Int.max
        if installed == nil || installed! < bundled {
            NSLog("[companion] 安装伴生 App（已装 \(installed.map(String.init) ?? "无")，新版 \(bundled)）")
            do {
                try ADB.check(["install", "-r", apk.path], serial: serial, timeout: 120)
            } catch {
                NSLog("[companion] 安装失败：\(error.localizedDescription)")
                return
            }
        }
        let p = package
        let commands = [
            "pm grant \(p) android.permission.WRITE_SECURE_SETTINGS",
            "pm grant \(p) android.permission.POST_NOTIFICATIONS",
            "cmd notification allow_listener \(p)/\(p).NotificationForwarder",
            "dumpsys deviceidle whitelist +\(p)",
            "am broadcast -n \(p)/.BootReceiver",  // 服务不对外导出，借开机广播接收器启动
        ]
        for c in commands {
            if let r = try? ADB.run(["shell", c], serial: serial, timeout: 15), !r.ok {
                NSLog("[companion] \(c) 失败：\(r.stderr)")
            }
        }
        do {
            try ADB.check(["reverse", "tcp:\(NotificationBridge.port)", "tcp:\(NotificationBridge.port)"], serial: serial)
            NSLog("[companion] 通知通道已建立 \(serial)")
        } catch {
            NSLog("[companion] adb reverse 失败：\(error.localizedDescription)")
        }
    }
}
