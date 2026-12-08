import Foundation

/// 定期查询 adb 设备列表。已配对的无线设备由 adb 自带的 mDNS 自动连接。
final class DeviceMonitor {
    static let shared = DeviceMonitor()

    var onChange: (([ADB.Device], Error?) -> Void)?
    private(set) var devices: [ADB.Device] = []
    private var timer: DispatchSourceTimer?
    private let queue = DispatchQueue(label: "device.monitor")
    private var lastError: String?

    func start() {
        queue.async { _ = try? ADB.run(["start-server"], timeout: 20) }
        let t = DispatchSource.makeTimerSource(queue: queue)
        t.schedule(deadline: .now(), repeating: 2)
        t.setEventHandler { [weak self] in self?.poll() }
        t.resume()
        timer = t
    }

    func stop() {
        timer?.cancel()
        timer = nil
    }

    private var idlePolls = 0

    private func poll() {
        do {
            var list = try ADB.devices()
            if !list.contains(where: { $0.state == "device" }) {
                // 没有可用设备：每隔几秒主动连接局域网里已配对手机的无线调试服务
                idlePolls += 1
                if idlePolls % 3 == 1 {
                    MDNS.connectServices()
                    list = try ADB.devices()
                }
            } else {
                idlePolls = 0
            }
            if list != devices || lastError != nil {
                devices = list
                lastError = nil
                DispatchQueue.main.async { self.onChange?(list, nil) }
            }
        } catch {
            let msg = error.localizedDescription
            if msg != lastError {
                lastError = msg
                devices = []
                DispatchQueue.main.async { self.onChange?([], error) }
            }
        }
    }

    /// 选择要连接的设备：优先上次用过的，其次无线设备。
    static func pick(_ list: [ADB.Device]) -> ADB.Device? {
        let ready = list.filter { $0.state == "device" }
        if let last = Settings.lastSerial, let d = ready.first(where: { $0.serial == last }) { return d }
        return ready.first(where: { $0.isWireless }) ?? ready.first
    }
}
