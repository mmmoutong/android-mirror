import Foundation

/// adb 命令行的轻量封装（自用：直接调用 Homebrew 安装的 adb）。
enum ADB {
    struct Result {
        let status: Int32
        let stdout: String
        let stderr: String
        var ok: Bool { status == 0 }
    }

    struct Device: Equatable {
        let serial: String
        let state: String          // device / unauthorized / offline ...
        let model: String?
        /// 无线连接：`ip:port` 或 mDNS 名（`adb-xxx._adb-tls-connect._tcp`）
        var isWireless: Bool { serial.contains(":") || serial.contains("._adb-tls-connect.") }
    }

    enum Failure: LocalizedError {
        case adbNotFound
        case commandFailed(String)

        var errorDescription: String? {
            switch self {
            case .adbNotFound:
                return "没有找到 adb。请先在终端运行：brew install --cask android-platform-tools"
            case .commandFailed(let msg):
                return msg
            }
        }
    }

    static let executable: String? = {
        let home = FileManager.default.homeDirectoryForCurrentUser.path
        let candidates = [
            ProcessInfo.processInfo.environment["ADB"],
            "/opt/homebrew/bin/adb",
            "/usr/local/bin/adb",
            "\(home)/Library/Android/sdk/platform-tools/adb",
        ].compactMap { $0 }
        return candidates.first { FileManager.default.isExecutableFile(atPath: $0) }
    }()

    /// 同步执行一条 adb 命令（在后台线程调用）。
    @discardableResult
    static func run(_ args: [String], serial: String? = nil, timeout: TimeInterval = 30) throws -> Result {
        guard let adb = executable else { throw Failure.adbNotFound }
        let p = Process()
        p.executableURL = URL(fileURLWithPath: adb)
        p.arguments = (serial.map { ["-s", $0] } ?? []) + args
        let out = Pipe(), err = Pipe()
        p.standardOutput = out
        p.standardError = err
        try p.run()

        // 读管道放在单独线程，避免输出过多时阻塞子进程
        var outData = Data(), errData = Data()
        let group = DispatchGroup()
        group.enter()
        DispatchQueue.global().async { outData = out.fileHandleForReading.readDataToEndOfFile(); group.leave() }
        group.enter()
        DispatchQueue.global().async { errData = err.fileHandleForReading.readDataToEndOfFile(); group.leave() }

        if group.wait(timeout: .now() + timeout) == .timedOut {
            p.terminate()
            throw Failure.commandFailed("adb \(args.joined(separator: " ")) 超时")
        }
        p.waitUntilExit()
        return Result(status: p.terminationStatus,
                      stdout: String(decoding: outData, as: UTF8.self),
                      stderr: String(decoding: errData, as: UTF8.self))
    }

    /// 执行并在失败时抛错。
    @discardableResult
    static func check(_ args: [String], serial: String? = nil, timeout: TimeInterval = 30) throws -> String {
        let r = try run(args, serial: serial, timeout: timeout)
        guard r.ok else {
            let msg = (r.stderr + r.stdout).trimmingCharacters(in: .whitespacesAndNewlines)
            throw Failure.commandFailed("adb \(args.first ?? "") 失败：\(msg)")
        }
        return r.stdout
    }

    /// 启动一个长期运行的 adb 进程（例如在手机上运行 scrcpy-server）。
    static func launch(_ args: [String], serial: String?, onOutput: @escaping (String) -> Void,
                       onExit: @escaping (Int32) -> Void) throws -> Process {
        guard let adb = executable else { throw Failure.adbNotFound }
        let p = Process()
        p.executableURL = URL(fileURLWithPath: adb)
        p.arguments = (serial.map { ["-s", $0] } ?? []) + args
        let pipe = Pipe()
        p.standardOutput = pipe
        p.standardError = pipe
        pipe.fileHandleForReading.readabilityHandler = { h in
            let data = h.availableData
            if data.isEmpty { h.readabilityHandler = nil; return }
            onOutput(String(decoding: data, as: UTF8.self))
        }
        p.terminationHandler = { onExit($0.terminationStatus) }
        try p.run()
        return p
    }

    static func devices() throws -> [Device] {
        let out = try check(["devices", "-l"], timeout: 10)
        return out.split(separator: "\n").dropFirst().compactMap { line in
            let parts = line.split(separator: " ", omittingEmptySubsequences: true)
            guard parts.count >= 2 else { return nil }
            let model = parts.first { $0.hasPrefix("model:") }.map { String($0.dropFirst(6)) }
            return Device(serial: String(parts[0]), state: String(parts[1]), model: model)
        }
    }

    static func shell(_ command: String, serial: String, timeout: TimeInterval = 15) throws -> String {
        try check(["shell", command], serial: serial, timeout: timeout)
            .trimmingCharacters(in: .whitespacesAndNewlines)
    }
}
