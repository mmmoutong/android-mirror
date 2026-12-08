import Foundation

/// 一次镜像会话：推送并启动手机端 scrcpy-server，建立 video + control 两条连接。
final class ScrcpySession {
    /// 必须与 Resources/scrcpy-server 的版本完全一致（scrcpy 协议无兼容性保证）。
    static let serverVersion = "5.0.1"
    static let devicePath = "/data/local/tmp/scrcpy-server.jar"

    enum Mode: String, CaseIterable {
        /// 锁屏模式：在手机上新建虚拟屏（手机尺寸布局），主屏可以锁定熄灭
        case virtualDisplay
        /// 完全镜像：镜像手机真实屏幕
        case mirror
        /// 大屏模式：虚拟屏 + 低 DPI，App 使用平板布局
        case largeScreen

        var title: String {
            switch self {
            case .virtualDisplay: return "锁屏"
            case .mirror: return "完全镜像"
            case .largeScreen: return "大屏"
            }
        }

        var usesVirtualDisplay: Bool { self != .mirror }

        /// 窗口副标题里的名字
        var statusName: String {
            switch self {
            case .virtualDisplay: return "锁屏模式"
            case .mirror: return "完全镜像"
            case .largeScreen: return "大屏模式"
            }
        }

        var symbol: String {
            switch self {
            case .virtualDisplay: return "lock.iphone"
            case .mirror: return "iphone"
            case .largeScreen: return "ipad.landscape"
            }
        }
    }

    struct Config {
        var mode: Mode
        var codec: VideoCodec = .h265
        var bitRate: Int = 16_000_000
        var maxFps: Int = 60
        /// 视频最长边上限（0 = 不限制）
        var maxSize: Int = 0
        /// 虚拟屏初始像素尺寸（锁屏模式）
        var displayWidth: Int = 1080
        var displayHeight: Int = 1440
        var dpi: Int = 320
        /// 锁屏模式下连接后自动打开的 App（包名，空则不打开）
        var startApp: String = ""
        /// local / fallback / hide；nil 表示不传，用 scrcpy 默认
        var imePolicy: String? = "hide"
    }

    struct Callbacks {
        var onStatus: (String) -> Void = { _ in }
        var onConnected: (_ deviceName: String, _ codec: VideoCodec) -> Void = { _, _ in }
        var onVideoSession: (_ width: Int, _ height: Int, _ clientResized: Bool) -> Void = { _, _, _ in }
        var onVideoPacket: (_ data: Data, _ isConfig: Bool, _ isKey: Bool) -> Void = { _, _, _ in }
        var onDeviceMessage: (DeviceMessage) -> Void = { _ in }
        var onEnded: (_ error: Error?) -> Void = { _ in }
    }

    let serial: String
    let config: Config
    var callbacks = Callbacks()

    private var listener: LocalListener?
    private var video: Connection?
    private var control: Connection?
    private var serverProcess: Process?
    private let controlQueue = DispatchQueue(label: "scrcpy.control")
    private let lock = NSLock()
    private var ended = false
    private var stopping = false

    init(serial: String, config: Config) {
        self.serial = serial
        self.config = config
    }

    static var bundledServerURL: URL? {
        if let url = Bundle.main.url(forResource: "scrcpy-server", withExtension: nil) { return url }
        // 开发时直接 `swift run`：使用 Homebrew scrcpy 自带的 server
        let brew = URL(fileURLWithPath: "/opt/homebrew/share/scrcpy/scrcpy-server")
        return FileManager.default.fileExists(atPath: brew.path) ? brew : nil
    }

    func start() {
        Thread.detachNewThread { [self] in
            do {
                try connect()
            } catch {
                finish(error)
            }
        }
    }

    func stop() {
        lock.lock()
        stopping = true
        lock.unlock()
        video?.close()
        control?.close()
        listener?.close()
        serverProcess?.terminate()
    }

    func send(_ msg: ControlMessage) {
        controlQueue.async { [weak self] in
            guard let c = self?.control else { return }
            do { try c.write(msg.serialize()) } catch { /* 读线程会报告断开 */ }
        }
    }

    // MARK: - 连接流程

    private func connect() throws {
        guard let server = Self.bundledServerURL else {
            throw ADB.Failure.commandFailed("找不到 scrcpy-server，请先 brew install scrcpy 或重新打包 App")
        }
        callbacks.onStatus("正在推送服务端…")
        try ADB.check(["push", server.path, Self.devicePath], serial: serial, timeout: 30)

        let scid = String(format: "%08x", UInt32.random(in: 1..<0x7fff_ffff))
        let listener = try LocalListener(portRange: 27183...27199)
        self.listener = listener
        let socketName = "localabstract:scrcpy_\(scid)"
        try ADB.check(["reverse", socketName, "tcp:\(listener.port)"], serial: serial)
        var tunnelRemoved = false
        let removeTunnel = { [serial] in
            if !tunnelRemoved {
                tunnelRemoved = true
                _ = try? ADB.run(["reverse", "--remove", socketName], serial: serial)
            }
        }
        defer { removeTunnel() }

        callbacks.onStatus("正在启动手机端服务…")
        var args = [
            "shell", "CLASSPATH=\(Self.devicePath)", "app_process", "/", "com.genymobile.scrcpy.Server",
            Self.serverVersion,
            "scid=\(scid)", "log_level=info",
            "audio=false",
            "video_codec=\(config.codec.serverName)",
            "video_bit_rate=\(config.bitRate)",
            "max_fps=\(config.maxFps)",
        ]
        if config.maxSize > 0 { args.append("max_size=\(config.maxSize)") }
        switch config.mode {
        case .virtualDisplay, .largeScreen:
            args += [
                "new_display=\(config.displayWidth)x\(config.displayHeight)/\(config.dpi)",
                "flex_display=true",
                "keep_active=true",
            ]
            if let ime = config.imePolicy { args.append("display_ime_policy=\(ime)") }
        case .mirror:
            break
        }

        serverProcess = try ADB.launch(args, serial: serial, onOutput: { text in
            for line in text.split(separator: "\n") { NSLog("[server] \(line)") }
        }, onExit: { [weak self] status in
            NSLog("[server] 进程退出 \(status)")
            self?.finish(status == 0 ? nil : ADB.Failure.commandFailed("手机端服务异常退出（\(status)），可能是编码器不支持当前设置"))
        })

        // 顺序：video → control（音频关闭）
        let video = try listener.accept(timeout: 15)
        self.video = video
        let control = try listener.accept(timeout: 5)
        self.control = control
        listener.close()
        removeTunnel() // 连接已建立，隧道不再需要

        let reader = VideoStreamReader(connection: video)
        let name = try reader.readDeviceName()
        let codec = try reader.readCodec()
        callbacks.onConnected(name, codec)

        if config.mode.usesVirtualDisplay && !config.startApp.isEmpty {
            send(.startApp(config.startApp))
        }

        Thread.detachNewThread { [self] in
            do {
                while true {
                    let msg = try DeviceMessage.read(from: control)
                    callbacks.onDeviceMessage(msg)
                }
            } catch {
                finish(error)
            }
        }

        // 当前线程负责读视频
        while true {
            switch try reader.next() {
            case let .session(w, h, resized):
                callbacks.onVideoSession(w, h, resized)
            case let .packet(data, isConfig, isKey, _):
                callbacks.onVideoPacket(data, isConfig, isKey)
            }
        }
    }

    private func finish(_ error: Error?) {
        lock.lock()
        if ended { lock.unlock(); return }
        ended = true
        let userStopped = stopping
        lock.unlock()

        video?.close()
        control?.close()
        listener?.close()
        serverProcess?.terminate()
        callbacks.onEnded(userStopped ? nil : error)
    }
}
