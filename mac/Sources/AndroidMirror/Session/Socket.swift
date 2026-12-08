import Foundation

enum SocketError: LocalizedError {
    case system(String)
    case timeout
    case closed

    var errorDescription: String? {
        switch self {
        case .system(let s): return "网络错误：\(s)"
        case .timeout: return "等待手机连接超时"
        case .closed: return "连接已断开"
        }
    }
}

/// 本机 127.0.0.1 上的 TCP 监听（配合 `adb reverse`，由手机端 scrcpy-server 主动连进来）。
final class LocalListener {
    let port: UInt16
    private var fd: Int32

    init(portRange: ClosedRange<UInt16>) throws {
        var lastError = "no port"
        for port in portRange {
            let s = socket(AF_INET, SOCK_STREAM, 0)
            guard s >= 0 else { throw SocketError.system(String(cString: strerror(errno))) }
            var yes: Int32 = 1
            setsockopt(s, SOL_SOCKET, SO_REUSEADDR, &yes, socklen_t(MemoryLayout<Int32>.size))
            var addr = sockaddr_in()
            addr.sin_family = sa_family_t(AF_INET)
            addr.sin_port = port.bigEndian
            addr.sin_addr.s_addr = inet_addr("127.0.0.1")
            let bound = withUnsafePointer(to: &addr) {
                $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                    bind(s, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
                }
            }
            if bound == 0 && listen(s, 4) == 0 {
                self.port = port
                self.fd = s
                return
            }
            lastError = String(cString: strerror(errno))
            Darwin.close(s)
        }
        throw SocketError.system("无法监听本地端口：\(lastError)")
    }

    func accept(timeout: TimeInterval) throws -> Connection {
        var pfd = pollfd(fd: fd, events: Int16(POLLIN), revents: 0)
        let r = poll(&pfd, 1, Int32(timeout * 1000))
        if r == 0 { throw SocketError.timeout }
        if r < 0 { throw SocketError.system(String(cString: strerror(errno))) }
        let c = Darwin.accept(fd, nil, nil)
        guard c >= 0 else { throw SocketError.system(String(cString: strerror(errno))) }
        var yes: Int32 = 1
        setsockopt(c, IPPROTO_TCP, TCP_NODELAY, &yes, socklen_t(MemoryLayout<Int32>.size))
        setsockopt(c, SOL_SOCKET, SO_NOSIGPIPE, &yes, socklen_t(MemoryLayout<Int32>.size))
        return Connection(fd: c)
    }

    func close() {
        if fd >= 0 { Darwin.close(fd); fd = -1 }
    }

    deinit { close() }
}

/// 阻塞式 TCP 连接，每条连接由各自的线程读写。
final class Connection {
    private var fd: Int32
    private let writeLock = NSLock()

    init(fd: Int32) { self.fd = fd }

    func readExactly(_ count: Int) throws -> Data {
        var data = Data(count: count)
        var got = 0
        try data.withUnsafeMutableBytes { (buf: UnsafeMutableRawBufferPointer) in
            while got < count {
                let n = Darwin.read(fd, buf.baseAddress! + got, count - got)
                if n == 0 { throw SocketError.closed }
                if n < 0 {
                    if errno == EINTR { continue }
                    throw SocketError.closed
                }
                got += n
            }
        }
        return data
    }

    /// 读到一些数据就返回（最多 max 字节）；对端关闭时抛 closed。
    func readSome(max: Int = 64 * 1024) throws -> Data {
        var buf = [UInt8](repeating: 0, count: max)
        while true {
            let n = Darwin.read(fd, &buf, max)
            if n > 0 { return Data(buf[0..<n]) }
            if n < 0 && errno == EINTR { continue }
            throw SocketError.closed
        }
    }

    func write(_ data: Data) throws {
        writeLock.lock(); defer { writeLock.unlock() }
        var sent = 0
        try data.withUnsafeBytes { (buf: UnsafeRawBufferPointer) in
            while sent < data.count {
                let n = Darwin.write(fd, buf.baseAddress! + sent, data.count - sent)
                if n < 0 {
                    if errno == EINTR { continue }
                    throw SocketError.closed
                }
                sent += n
            }
        }
    }

    func close() {
        if fd >= 0 {
            shutdown(fd, SHUT_RDWR)
            Darwin.close(fd)
            fd = -1
        }
    }

    deinit { close() }
}

extension Data {
    func u16(at i: Int) -> UInt16 { (UInt16(self[startIndex + i]) << 8) | UInt16(self[startIndex + i + 1]) }
    func u32(at i: Int) -> UInt32 { (0..<4).reduce(UInt32(0)) { ($0 << 8) | UInt32(self[startIndex + i + $1]) } }
    func u64(at i: Int) -> UInt64 { (0..<8).reduce(UInt64(0)) { ($0 << 8) | UInt64(self[startIndex + i + $1]) } }

    mutating func appendBE(_ v: UInt8) { append(v) }
    mutating func appendBE(_ v: UInt16) { append(contentsOf: [UInt8(v >> 8), UInt8(v & 0xff)]) }
    mutating func appendBE(_ v: UInt32) { for s in stride(from: 24, through: 0, by: -8) { append(UInt8((v >> UInt32(s)) & 0xff)) } }
    mutating func appendBE(_ v: UInt64) { for s in stride(from: 56, through: 0, by: -8) { append(UInt8((v >> UInt64(s)) & 0xff)) } }
    mutating func appendBE(_ v: Int32) { appendBE(UInt32(bitPattern: v)) }
}
