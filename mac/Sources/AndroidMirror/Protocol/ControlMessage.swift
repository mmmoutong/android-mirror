import Foundation

/// scrcpy 5.0.1 控制消息（Mac → 手机），序列化格式对照 app/src/control_msg.c。
/// 协议没有兼容性保证：升级 scrcpy-server 时必须逐项核对。
enum ControlMessage {
    enum KeyAction: UInt8 { case down = 0, up = 1 }
    enum MotionAction: UInt8 { case down = 0, up = 1, move = 2, cancel = 3 }

    static let pointerFinger: UInt64 = UInt64(bitPattern: -2)
    static let pointerVirtualFinger: UInt64 = UInt64(bitPattern: -3)

    struct Position {
        var x: Int32
        var y: Int32
        var frameWidth: UInt16
        var frameHeight: UInt16
    }

    case injectKeycode(action: KeyAction, keycode: Int32, repeatCount: UInt32 = 0, metaState: UInt32 = 0)
    case injectText(String)
    case injectTouch(action: MotionAction, pointerId: UInt64, position: Position, pressure: Float,
                     actionButton: UInt32 = 0, buttons: UInt32 = 0)
    case injectScroll(position: Position, hscroll: Float, vscroll: Float, buttons: UInt32 = 0)
    case backOrScreenOn(action: KeyAction)
    case expandNotificationPanel
    case expandSettingsPanel
    case collapsePanels
    case getClipboard(copyKey: UInt8)            // 0 none, 1 copy, 2 cut
    case setClipboard(sequence: UInt64, text: String, paste: Bool)
    case setDisplayPower(on: Bool)
    case rotateDevice
    case startApp(String)
    case resetVideo
    case resizeDisplay(width: UInt16, height: UInt16)
    case scanFile(path: String)

    // 与 enum sc_control_msg_type 的顺序一致
    private var typeId: UInt8 {
        switch self {
        case .injectKeycode: return 0
        case .injectText: return 1
        case .injectTouch: return 2
        case .injectScroll: return 3
        case .backOrScreenOn: return 4
        case .expandNotificationPanel: return 5
        case .expandSettingsPanel: return 6
        case .collapsePanels: return 7
        case .getClipboard: return 8
        case .setClipboard: return 9
        case .setDisplayPower: return 10
        case .rotateDevice: return 11
        // 12-14 UHID, 15 OPEN_HARD_KEYBOARD_SETTINGS
        case .startApp: return 16
        case .resetVideo: return 17
        // 18-20 camera
        case .resizeDisplay: return 21
        case .scanFile: return 22
        }
    }

    static let injectTextMaxBytes = 300
    static let clipboardMaxBytes = (1 << 18) - 14

    func serialize() -> Data {
        var d = Data([typeId])
        switch self {
        case let .injectKeycode(action, keycode, repeatCount, metaState):
            d.appendBE(action.rawValue)
            d.appendBE(keycode)
            d.appendBE(repeatCount)
            d.appendBE(metaState)
        case let .injectText(text):
            d.appendString(text, maxBytes: Self.injectTextMaxBytes, lengthBytes: 4)
        case let .injectTouch(action, pointerId, position, pressure, actionButton, buttons):
            d.appendBE(action.rawValue)
            d.appendBE(pointerId)
            d.append(position)
            d.appendBE(Self.u16fp(pressure))
            d.appendBE(actionButton)
            d.appendBE(buttons)
        case let .injectScroll(position, hscroll, vscroll, buttons):
            d.append(position)
            d.appendBE(UInt16(bitPattern: Self.i16fp(max(-1, min(1, hscroll / 16)))))
            d.appendBE(UInt16(bitPattern: Self.i16fp(max(-1, min(1, vscroll / 16)))))
            d.appendBE(buttons)
        case let .backOrScreenOn(action):
            d.appendBE(action.rawValue)
        case let .getClipboard(copyKey):
            d.appendBE(copyKey)
        case let .setClipboard(sequence, text, paste):
            d.appendBE(sequence)
            d.appendBE(UInt8(paste ? 1 : 0))
            d.appendString(text, maxBytes: Self.clipboardMaxBytes, lengthBytes: 4)
        case let .setDisplayPower(on):
            d.appendBE(UInt8(on ? 1 : 0))
        case let .startApp(name):
            d.appendString(name, maxBytes: 255, lengthBytes: 1)
        case let .resizeDisplay(width, height):
            d.appendBE(width)
            d.appendBE(height)
        case let .scanFile(path):
            d.appendString(path, maxBytes: 256, lengthBytes: 4)
        case .expandNotificationPanel, .expandSettingsPanel, .collapsePanels, .rotateDevice, .resetVideo:
            break
        }
        return d
    }

    /// float [0,1] → u16 定点
    static func u16fp(_ f: Float) -> UInt16 {
        let u = UInt32(max(0, min(1, f)) * 65536)
        return UInt16(min(u, 0xffff))
    }

    /// float [-1,1] → i16 定点
    static func i16fp(_ f: Float) -> Int16 {
        let i = Int32(f * 32768)
        return Int16(max(-0x8000, min(0x7fff, i)))
    }
}

private extension Data {
    mutating func append(_ p: ControlMessage.Position) {
        appendBE(p.x)
        appendBE(p.y)
        appendBE(p.frameWidth)
        appendBE(p.frameHeight)
    }

    /// 写入按 UTF-8 字符边界截断的字符串，前缀长度字段（1 或 4 字节）。
    mutating func appendString(_ s: String, maxBytes: Int, lengthBytes: Int) {
        var bytes = Array(s.utf8)
        if bytes.count > maxBytes {
            var cut = maxBytes
            // 不要截在多字节字符中间（UTF-8 续字节形如 10xxxxxx）
            while cut > 0 && (bytes[cut] & 0xC0) == 0x80 { cut -= 1 }
            bytes = Array(bytes[..<cut])
        }
        if lengthBytes == 1 { appendBE(UInt8(bytes.count)) } else { appendBE(UInt32(bytes.count)) }
        append(contentsOf: bytes)
    }
}

/// 手机 → Mac 的设备消息（对照 app/src/device_msg.c）。
enum DeviceMessage {
    case clipboard(String)
    case ackClipboard(sequence: UInt64)
    case uhidOutput(id: UInt16, data: Data)

    /// 从连接中读取一条完整消息。
    static func read(from c: Connection) throws -> DeviceMessage {
        let type = try c.readExactly(1)[0]
        switch type {
        case 0:
            let len = Int(try c.readExactly(4).u32(at: 0))
            let text = len > 0 ? try c.readExactly(len) : Data()
            return .clipboard(String(decoding: text, as: UTF8.self))
        case 1:
            return .ackClipboard(sequence: try c.readExactly(8).u64(at: 0))
        case 2:
            let head = try c.readExactly(4)
            let size = Int(head.u16(at: 2))
            return .uhidOutput(id: head.u16(at: 0), data: size > 0 ? try c.readExactly(size) : Data())
        default:
            throw SocketError.system("未知的设备消息类型 \(type)")
        }
    }
}
