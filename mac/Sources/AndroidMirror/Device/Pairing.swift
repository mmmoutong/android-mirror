import AppKit
import CoreImage.CIFilterBuiltins

/// 首次无线配对：Mac 显示二维码 → 手机「无线调试 → 使用二维码配对设备」扫描
/// → 手机以二维码里的名字广播 `_adb-tls-pairing._tcp` → 发现后执行 `adb pair`。
/// mDNS 发现交给 adb 自己（`adb mdns services`），App 不直接做局域网扫描。
final class Pairing {
    let serviceName: String
    let password: String
    var onPaired: ((String) -> Void)?
    var onFailed: ((String) -> Void)?

    private var timer: DispatchSourceTimer?
    private let queue = DispatchQueue(label: "pairing")
    private var pairing = false

    init() {
        let chars = Array("abcdefghjkmnpqrstuvwxyz23456789")
        serviceName = "AndroidMirror-" + String((0..<6).map { _ in chars.randomElement()! })
        password = String((0..<10).map { _ in chars.randomElement()! })
    }

    /// 配对码配对：`adb pair <ip:port> <code>`（在后台线程调用）
    static func pair(address: String, code: String) -> Result<Void, Error> {
        do {
            let out = try ADB.check(["pair", address, code], timeout: 20)
            guard out.contains("Successfully paired") else {
                throw ADB.Failure.commandFailed(out.trimmingCharacters(in: .whitespacesAndNewlines))
            }
            let host = address.split(separator: ":").first.map(String.init) ?? ""
            MDNS.connectServices(host: host)
            return .success(())
        } catch {
            return .failure(error)
        }
    }

    /// Android Studio 使用的同一格式
    var qrPayload: String { "WIFI:T:ADB;S:\(serviceName);P:\(password);;" }

    func qrImage(size: CGFloat) -> NSImage? {
        let filter = CIFilter.qrCodeGenerator()
        filter.message = Data(qrPayload.utf8)
        filter.correctionLevel = "M"
        guard let output = filter.outputImage else { return nil }
        let scale = size / output.extent.width
        let scaled = output.transformed(by: CGAffineTransform(scaleX: scale, y: scale))
        let rep = NSCIImageRep(ciImage: scaled)
        let image = NSImage(size: rep.size)
        image.addRepresentation(rep)
        return image
    }

    func start() {
        let t = DispatchSource.makeTimerSource(queue: queue)
        t.schedule(deadline: .now(), repeating: 1.5)
        t.setEventHandler { [weak self] in self?.poll() }
        t.resume()
        timer = t
    }

    func stop() {
        timer?.cancel()
        timer = nil
    }

    private func poll() {
        guard !pairing, let services = try? MDNS.services() else { return }
        guard let target = services.first(where: { $0.name == serviceName && $0.type == "_adb-tls-pairing._tcp" }) else { return }
        pairing = true
        do {
            let out = try ADB.check(["pair", target.address, password], timeout: 20)
            guard out.contains("Successfully paired") else { throw ADB.Failure.commandFailed(out) }
            stop()
            // 配对后连接手机的 _adb-tls-connect 服务（adb 一般也会自动连）
            let host = target.address.split(separator: ":").first.map(String.init) ?? ""
            MDNS.connectServices(host: host)
            DispatchQueue.main.async { self.onPaired?(target.address) }
        } catch {
            pairing = false
            let msg = error.localizedDescription
            DispatchQueue.main.async { self.onFailed?(msg) }
        }
    }
}

/// `adb mdns services` 的解析与辅助连接。
enum MDNS {
    struct Service {
        let name: String
        let type: String
        let address: String   // ip:port
    }

    static func services() throws -> [Service] {
        let out = try ADB.check(["mdns", "services"], timeout: 5)
        return out.split(separator: "\n").compactMap { line in
            let parts = line.split(whereSeparator: { $0 == "\t" || $0 == " " })
            guard parts.count >= 3, parts[1].hasPrefix("_adb") else { return nil }
            return Service(name: String(parts[0]), type: String(parts[1].trimmingCharacters(in: CharacterSet(charactersIn: "."))),
                           address: String(parts[2]))
        }
    }

    /// 对发现的 `_adb-tls-connect._tcp` 服务执行 adb connect（未配对的设备会被拒绝，无副作用）。
    /// host 为空时尝试所有。
    static func connectServices(host: String = "") {
        guard let list = try? services() else { return }
        for s in list where s.type == "_adb-tls-connect._tcp" && (host.isEmpty || s.address.hasPrefix(host + ":")) {
            _ = try? ADB.run(["connect", s.address], timeout: 8)
        }
    }
}
