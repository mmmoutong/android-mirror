import AppKit

/// 双向剪贴板：
/// - Mac 复制 → 立即同步到手机（这样在手机界面里长按「粘贴」也能用）
/// - 手机复制 → scrcpy-server 自动推送过来 → 写入 Mac 剪贴板
/// 手机端在「由我们设置剪贴板」时不会回推，所以中文注入不会污染 Mac 剪贴板。
final class ClipboardSync {
    private let send: (ControlMessage) -> Void
    private var timer: Timer?
    private var lastChangeCount = NSPasteboard.general.changeCount
    private var sequence: UInt64 = 1

    init(send: @escaping (ControlMessage) -> Void) {
        self.send = send
    }

    func start() {
        // 会话开始时先把 Mac 当前剪贴板同步过去
        lastChangeCount = -1
        timer = Timer.scheduledTimer(withTimeInterval: 0.5, repeats: true) { [weak self] _ in self?.poll() }
        poll()
    }

    func stop() {
        timer?.invalidate()
        timer = nil
    }

    private func poll() {
        let pb = NSPasteboard.general
        guard pb.changeCount != lastChangeCount else { return }
        lastChangeCount = pb.changeCount
        guard let text = pb.string(forType: .string), !text.isEmpty else { return }
        send(.setClipboard(sequence: nextSequence(), text: text, paste: false))
    }

    /// 在主线程调用：手机剪贴板变化。返回 Mac 剪贴板是否被更新。
    @discardableResult
    func deviceClipboardChanged(_ text: String) -> Bool {
        let pb = NSPasteboard.general
        if pb.string(forType: .string) == text { return false }
        pb.clearContents()
        pb.setString(text, forType: .string)
        lastChangeCount = pb.changeCount // 不要再同步回手机
        return true
    }

    /// Cmd+V：把 Mac 剪贴板内容设到手机并粘贴
    func pasteMacClipboard() {
        let pb = NSPasteboard.general
        guard let text = pb.string(forType: .string), !text.isEmpty else { return }
        lastChangeCount = pb.changeCount
        send(.setClipboard(sequence: nextSequence(), text: text, paste: true))
    }

    /// 注入输入法上屏的非 ASCII 文字（借手机剪贴板粘贴；Mac 剪贴板不受影响）
    func injectViaPaste(_ text: String) {
        send(.setClipboard(sequence: nextSequence(), text: text, paste: true))
    }

    private func nextSequence() -> UInt64 {
        defer { sequence += 1 }
        return sequence
    }
}
