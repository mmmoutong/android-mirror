import Foundation

/// scrcpy 视频流解析（对照 doc/develop.md「Video and audio」）。
enum VideoCodec: UInt32 {
    case h264 = 0x6832_3634
    case h265 = 0x6832_3635
    case av1 = 0x0061_7631

    var serverName: String {
        switch self {
        case .h264: return "h264"
        case .h265: return "h265"
        case .av1: return "av1"
        }
    }
}

enum VideoEvent {
    /// 新的采集会话（启动、旋转、虚拟屏尺寸变化时）。`clientResized` 表示是本端请求的缩放导致的。
    case session(width: Int, height: Int, clientResized: Bool)
    case packet(data: Data, isConfig: Bool, isKeyFrame: Bool, pts: UInt64)
}

struct VideoStreamReader {
    let connection: Connection

    /// 第一条 socket 上的设备名（64 字节，\0 结尾）。
    func readDeviceName() throws -> String {
        let raw = try connection.readExactly(64)
        let bytes = raw.prefix { $0 != 0 }
        return String(decoding: bytes, as: UTF8.self)
    }

    func readCodec() throws -> VideoCodec {
        let id = try connection.readExactly(4).u32(at: 0)
        guard let codec = VideoCodec(rawValue: id) else {
            throw SocketError.system(String(format: "不支持的视频编码 0x%08x", id))
        }
        return codec
    }

    func next() throws -> VideoEvent {
        let header = try connection.readExactly(12)
        if header[header.startIndex] & 0x80 != 0 {
            // session packet
            let resized = header[header.startIndex + 3] & 0x01 != 0
            return .session(width: Int(header.u32(at: 4)), height: Int(header.u32(at: 8)), clientResized: resized)
        }
        let ptsAndFlags = header.u64(at: 0)
        let isConfig = ptsAndFlags & (1 << 62) != 0
        let isKey = ptsAndFlags & (1 << 61) != 0
        let pts = ptsAndFlags & ((1 << 61) - 1)
        let size = Int(header.u32(at: 8))
        guard size > 0, size < 64 << 20 else { throw SocketError.system("异常的视频包大小 \(size)") }
        let data = try connection.readExactly(size)
        return .packet(data: data, isConfig: isConfig, isKeyFrame: isKey, pts: pts)
    }
}
