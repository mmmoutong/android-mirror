import AppKit
import UserNotifications

/// 接收手机伴生 App 转发的通知，在 Mac 上显示提醒。
/// 手机经 `adb reverse tcp:27200 tcp:27200` 连到本机 127.0.0.1:27200，每行一个 JSON。
final class NotificationBridge: NSObject, UNUserNotificationCenterDelegate {
    static let shared = NotificationBridge()
    static let port: UInt16 = 27200

    /// 点击通知时调用（打开镜像窗口）
    var onActivate: (() -> Void)?
    /// 镜像窗口是否在最前（在最前时不弹横幅，手机画面上本来就看得到）
    var isMirrorFrontmost: () -> Bool = { false }

    private var listener: LocalListener?
    private var connections: [Connection] = []
    private let lock = NSLock()
    private var mirroring = false
    private var center: UNUserNotificationCenter? {
        Bundle.main.bundleIdentifier == nil ? nil : UNUserNotificationCenter.current() // `swift run` 时没有 bundle
    }

    func start() {
        if let center {
            center.delegate = self
            center.requestAuthorization(options: [.alert, .sound]) { granted, error in
                NSLog("[notify] 通知权限：\(granted) \(error?.localizedDescription ?? "")")
            }
        }
        do {
            let l = try LocalListener(portRange: Self.port...Self.port)
            listener = l
            Thread.detachNewThread { [weak self] in self?.acceptLoop(l) }
        } catch {
            NSLog("[notify] 无法监听 \(Self.port)：\(error.localizedDescription)")
        }
    }

    /// 告诉手机当前是否在镜像（手机端据此持有 WifiLock，防止锁屏断流）
    func setMirroring(_ active: Bool) {
        lock.lock()
        mirroring = active
        let conns = connections
        lock.unlock()
        for c in conns { send(["type": "mirroring", "active": active], to: c) }
    }

    private func acceptLoop(_ l: LocalListener) {
        while true {
            do {
                let c = try l.accept(timeout: 3600)
                lock.lock()
                connections.append(c)
                let active = mirroring
                lock.unlock()
                send(["type": "mirroring", "active": active], to: c)
                Thread.detachNewThread { [weak self] in self?.readLoop(c) }
            } catch SocketError.timeout {
                continue
            } catch {
                return
            }
        }
    }

    private func readLoop(_ c: Connection) {
        var buffer = Data()
        defer {
            lock.lock()
            connections.removeAll { $0 === c }
            lock.unlock()
            c.close()
        }
        while let chunk = try? c.readSome() {
            buffer.append(chunk)
            while let nl = buffer.firstIndex(of: 0x0A) {
                let line = buffer[buffer.startIndex..<nl]
                buffer.removeSubrange(buffer.startIndex...nl)
                if let obj = try? JSONSerialization.jsonObject(with: line) as? [String: Any] {
                    handle(obj)
                }
            }
        }
    }

    private func send(_ obj: [String: Any], to c: Connection) {
        guard var data = try? JSONSerialization.data(withJSONObject: obj) else { return }
        data.append(0x0A)
        try? c.write(data)
    }

    private func handle(_ msg: [String: Any]) {
        switch msg["type"] as? String {
        case "hello":
            NSLog("[notify] 伴生 App 已连接，版本 \(msg["version"] ?? "?")")
        case "notification":
            guard Settings.showNotifications, let center, let key = msg["key"] as? String else { return }
            let content = UNMutableNotificationContent()
            let app = msg["app"] as? String ?? ""
            let title = msg["title"] as? String ?? ""
            content.title = title.isEmpty ? app : title
            if !title.isEmpty && !app.isEmpty { content.subtitle = app }
            content.body = msg["text"] as? String ?? ""
            content.sound = .default
            content.threadIdentifier = msg["pkg"] as? String ?? "phone"
            center.add(UNNotificationRequest(identifier: key, content: content, trigger: nil))
        case "notificationRemoved":
            guard let center, let key = msg["key"] as? String else { return }
            center.removeDeliveredNotifications(withIdentifiers: [key])
        default:
            break
        }
    }

    // MARK: - UNUserNotificationCenterDelegate

    func userNotificationCenter(_ center: UNUserNotificationCenter, willPresent notification: UNNotification,
                                withCompletionHandler completionHandler: @escaping (UNNotificationPresentationOptions) -> Void) {
        DispatchQueue.main.async {
            completionHandler(self.isMirrorFrontmost() ? [] : [.banner, .sound, .list])
        }
    }

    func userNotificationCenter(_ center: UNUserNotificationCenter, didReceive response: UNNotificationResponse,
                                withCompletionHandler completionHandler: @escaping () -> Void) {
        DispatchQueue.main.async {
            self.onActivate?()
            completionHandler()
        }
    }
}
