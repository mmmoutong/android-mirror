import AppKit
import AVFoundation

protocol MirrorViewDelegate: AnyObject {
    func mirrorView(_ view: MirrorView, send message: ControlMessage)
    /// Mac 输入法上屏的文字
    func mirrorView(_ view: MirrorView, insertText text: String)
    /// Cmd+V：把 Mac 剪贴板粘贴到手机
    func mirrorViewPaste(_ view: MirrorView)
    func mirrorView(_ view: MirrorView, didDropFiles urls: [URL])
    /// 鼠标在画面上移动 / 离开 / 开始打字（用于显示和隐藏悬浮三键）
    func mirrorViewPointerMoved(_ view: MirrorView)
    func mirrorViewPointerExited(_ view: MirrorView)
    func mirrorViewDidType(_ view: MirrorView)
}

/// 显示手机画面并把鼠标、触控板、键盘、输入法、拖拽转换成控制消息。
final class MirrorView: NSView, NSTextInputClient {
    weak var delegate: MirrorViewDelegate?

    /// 当前视频帧尺寸（像素）。触摸坐标必须以它为基准，否则手机端会丢弃事件。
    var frameSize: CGSize = .zero

    private var videoLayer: CALayer?
    private var markedText = NSMutableAttributedString()
    private var currentKeyEvent: NSEvent?
    private var fingerDown = false
    private var pinch: (center: CGPoint, distance: CGFloat)?

    override init(frame: NSRect) {
        super.init(frame: frame)
        wantsLayer = true
        layer?.backgroundColor = NSColor.black.cgColor
        registerForDraggedTypes([.fileURL])
        setAccessibilityElement(true)
        setAccessibilityRole(.image)
        setAccessibilityLabel("手机画面")
    }

    required init?(coder: NSCoder) { fatalError() }

    override var isFlipped: Bool { true }
    override var acceptsFirstResponder: Bool { true }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    func setVideoLayer(_ newLayer: CALayer?) {
        videoLayer?.removeFromSuperlayer()
        videoLayer = newLayer
        if let newLayer {
            newLayer.frame = bounds
            layer?.insertSublayer(newLayer, at: 0)
        }
    }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        trackingAreas.forEach(removeTrackingArea)
        addTrackingArea(NSTrackingArea(rect: bounds,
                                       options: [.mouseMoved, .mouseEnteredAndExited, .activeInKeyWindow, .inVisibleRect],
                                       owner: self, userInfo: nil))
    }

    override func mouseMoved(with event: NSEvent) { delegate?.mirrorViewPointerMoved(self) }
    override func mouseEntered(with event: NSEvent) { delegate?.mirrorViewPointerMoved(self) }
    override func mouseExited(with event: NSEvent) { delegate?.mirrorViewPointerExited(self) }

    override func layout() {
        super.layout()
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        videoLayer?.frame = bounds
        CATransaction.commit()
    }

    // MARK: - 坐标换算

    /// 画面在视图中的实际区域（等比缩放居中）
    private var contentRect: CGRect {
        guard frameSize.width > 0, frameSize.height > 0 else { return bounds }
        return AVMakeRect(aspectRatio: frameSize, insideRect: bounds)
    }

    private func position(for point: CGPoint) -> ControlMessage.Position? {
        guard frameSize.width > 0 else { return nil }
        let r = contentRect
        let x = (point.x - r.minX) / r.width * frameSize.width
        let y = (point.y - r.minY) / r.height * frameSize.height
        return .init(x: Int32(max(0, min(frameSize.width - 1, x))),
                     y: Int32(max(0, min(frameSize.height - 1, y))),
                     frameWidth: UInt16(frameSize.width), frameHeight: UInt16(frameSize.height))
    }

    private func location(_ event: NSEvent) -> CGPoint { convert(event.locationInWindow, from: nil) }

    // MARK: - 鼠标 → 触摸

    private func touch(_ action: ControlMessage.MotionAction, at point: CGPoint,
                       pointer: UInt64 = ControlMessage.pointerFinger) {
        guard let pos = position(for: point) else { return }
        delegate?.mirrorView(self, send: .injectTouch(action: action, pointerId: pointer, position: pos,
                                                      pressure: action == .up ? 0 : 1,
                                                      actionButton: 0, buttons: 0))
    }

    override func mouseDown(with event: NSEvent) {
        window?.makeFirstResponder(self)
        fingerDown = true
        touch(.down, at: location(event))
    }

    override func mouseDragged(with event: NSEvent) {
        guard fingerDown else { return }
        touch(.move, at: location(event))
    }

    override func mouseUp(with event: NSEvent) {
        guard fingerDown else { return }
        fingerDown = false
        touch(.up, at: location(event))
    }

    /// 右键 = 返回
    override func rightMouseDown(with event: NSEvent) { pressKey(AKey.back) }

    /// 中键 = 主屏
    override func otherMouseDown(with event: NSEvent) { pressKey(AKey.home) }

    // MARK: - 触控板

    override func scrollWheel(with event: NSEvent) {
        guard let pos = position(for: location(event)) else { return }
        // 触控板给的是像素级增量，鼠标滚轮给的是行数
        let speed = CGFloat(Settings.scrollSpeed)
        let k: CGFloat = (event.hasPreciseScrollingDeltas ? 24 : 1) / speed
        let v = Float(event.scrollingDeltaY / k)
        let h = Float(-event.scrollingDeltaX / k)
        guard v != 0 || h != 0 else { return }
        delegate?.mirrorView(self, send: .injectScroll(position: pos, hscroll: h, vscroll: v))
    }

    /// 双指捏合 → 模拟两根手指缩放
    override func magnify(with event: NSEvent) {
        let p = location(event)
        switch event.phase {
        case .began:
            let d = min(contentRect.width, contentRect.height) / 6
            pinch = (p, d)
            pinchTouch(.down)
        case .changed:
            guard var pinch else { return }
            pinch.distance = max(10, pinch.distance * (1 + event.magnification))
            self.pinch = pinch
            pinchTouch(.move)
        case .ended, .cancelled:
            pinchTouch(.up)
            pinch = nil
        default:
            break
        }
    }

    private func pinchTouch(_ action: ControlMessage.MotionAction) {
        guard let pinch else { return }
        let a = CGPoint(x: pinch.center.x - pinch.distance, y: pinch.center.y - pinch.distance)
        let b = CGPoint(x: pinch.center.x + pinch.distance, y: pinch.center.y + pinch.distance)
        touch(action, at: a, pointer: ControlMessage.pointerFinger)
        touch(action, at: b, pointer: ControlMessage.pointerVirtualFinger)
    }

    // MARK: - 键盘

    func pressKey(_ key: Int32, meta: UInt32 = 0) {
        delegate?.mirrorView(self, send: .injectKeycode(action: .down, keycode: key, metaState: meta))
        delegate?.mirrorView(self, send: .injectKeycode(action: .up, keycode: key, metaState: meta))
    }

    // 编辑菜单的标准动作：⌘C/⌘X/⌘V/⌘A/⌘Z 走菜单，再由这里转成手机上的操作
    @objc func copy(_ sender: Any?) { pressKey(AKey.c, meta: AKey.metaCtrl) }
    @objc func cut(_ sender: Any?) { pressKey(AKey.x, meta: AKey.metaCtrl) }
    @objc func paste(_ sender: Any?) { delegate?.mirrorViewPaste(self) }
    @objc override func selectAll(_ sender: Any?) { pressKey(AKey.a, meta: AKey.metaCtrl) }
    @objc func undo(_ sender: Any?) { pressKey(AKey.z, meta: AKey.metaCtrl) }
    @objc func redo(_ sender: Any?) { pressKey(AKey.z, meta: AKey.metaCtrl | AKey.metaShift) }

    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        // Cmd+方向键 / Cmd+退格 交给输入系统转成编辑命令（移到行首、删到行首等）
        if window?.firstResponder === self, event.modifierFlags.contains(.command),
           let special = event.specialKey,
           [.leftArrow, .rightArrow, .upArrow, .downArrow, .delete].contains(special) {
            keyDown(with: event)
            return true
        }
        return super.performKeyEquivalent(with: event)
    }

    override func keyDown(with event: NSEvent) {
        delegate?.mirrorViewDidType(self)
        currentKeyEvent = event
        defer { currentKeyEvent = nil }
        // 统一经过输入法：中文候选时回车/退格由输入法消化，上屏后再走 insertText
        interpretKeyEvents([event])
    }

    // MARK: - NSTextInputClient（Mac 输入法）

    func insertText(_ string: Any, replacementRange: NSRange) {
        let text = (string as? NSAttributedString)?.string ?? (string as? String) ?? ""
        markedText = NSMutableAttributedString()
        guard !text.isEmpty else { return }
        delegate?.mirrorView(self, insertText: text)
    }

    override func doCommand(by selector: Selector) {
        if NSStringFromSelector(selector) == "deleteToBeginningOfLine:" {
            // Cmd+退格：选中到行首再删除
            pressKey(AKey.moveHome, meta: AKey.metaShift)
            pressKey(AKey.del)
            return
        }
        if let (key, extraMeta) = AKey.command(selector) {
            let flags = currentKeyEvent?.modifierFlags ?? []
            var meta = extraMeta
            if flags.contains(.shift) { meta |= AKey.metaShift }
            pressKey(key, meta: meta)
        }
    }

    func setMarkedText(_ string: Any, selectedRange: NSRange, replacementRange: NSRange) {
        if let s = string as? NSAttributedString { markedText = NSMutableAttributedString(attributedString: s) }
        else if let s = string as? String { markedText = NSMutableAttributedString(string: s) }
    }

    func unmarkText() { markedText = NSMutableAttributedString() }
    func selectedRange() -> NSRange { NSRange(location: markedText.length, length: 0) }
    func markedRange() -> NSRange {
        markedText.length > 0 ? NSRange(location: 0, length: markedText.length) : NSRange(location: NSNotFound, length: 0)
    }
    func hasMarkedText() -> Bool { markedText.length > 0 }
    func attributedSubstring(forProposedRange range: NSRange, actualRange: NSRangePointer?) -> NSAttributedString? { nil }
    func validAttributesForMarkedText() -> [NSAttributedString.Key] { [] }
    func characterIndex(for point: NSPoint) -> Int { NSNotFound }

    /// 输入法候选框的位置：放在画面底部附近（手机输入框通常在下方）
    func firstRect(forCharacterRange range: NSRange, actualRange: NSRangePointer?) -> NSRect {
        let r = contentRect
        let local = NSRect(x: r.minX + 16, y: r.maxY - 60, width: 1, height: 20)
        guard let window else { return .zero }
        return window.convertToScreen(convert(local, to: nil))
    }

    // MARK: - 拖拽文件

    override func draggingEntered(_ sender: NSDraggingInfo) -> NSDragOperation {
        sender.draggingPasteboard.canReadObject(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) ? .copy : []
    }

    override func performDragOperation(_ sender: NSDraggingInfo) -> Bool {
        let urls = sender.draggingPasteboard.readObjects(forClasses: [NSURL.self],
                                                         options: [.urlReadingFileURLsOnly: true]) as? [URL] ?? []
        guard !urls.isEmpty else { return false }
        delegate?.mirrorView(self, didDropFiles: urls)
        return true
    }
}
