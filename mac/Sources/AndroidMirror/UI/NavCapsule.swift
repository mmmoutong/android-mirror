import AppKit

/// 画面下方悬浮的安卓三键（返回 · 桌面 · 后台）。
/// 鼠标在窗口内移动时淡入，静止一会儿、开始打字或鼠标离开窗口时淡出，避免挡住手机底部的输入框。
final class NavCapsule: NSView {
    var onBack: () -> Void = {}
    var onHome: () -> Void = {}
    var onRecents: () -> Void = {}

    /// 没有画面时不显示
    var isEnabled = false {
        didSet { if !isEnabled { setShown(false, animated: false) } }
    }

    private var hovering = false
    private var hideWork: DispatchWorkItem?
    private static let idleDelay: TimeInterval = 2.5

    override init(frame: NSRect) {
        super.init(frame: frame)
        let buttons = NSStackView(views: [
            Self.button("arrowtriangle.backward", label: "返回", tip: "返回（⌘[ / 右键 / Esc）", target: self, action: #selector(back)),
            Self.button("circle", label: "桌面", tip: "桌面（⌘1）", target: self, action: #selector(home)),
            Self.button("square", label: "后台", tip: "后台（⌘2）", target: self, action: #selector(recents)),
        ])
        buttons.spacing = 18
        buttons.edgeInsets = NSEdgeInsets(top: 4, left: 14, bottom: 4, right: 14)
        buttons.translatesAutoresizingMaskIntoConstraints = false

        let background = Self.makeGlass(content: buttons)
        background.translatesAutoresizingMaskIntoConstraints = false
        addSubview(background)
        NSLayoutConstraint.activate([
            background.leadingAnchor.constraint(equalTo: leadingAnchor),
            background.trailingAnchor.constraint(equalTo: trailingAnchor),
            background.topAnchor.constraint(equalTo: topAnchor),
            background.bottomAnchor.constraint(equalTo: bottomAnchor),
        ])
        alphaValue = 0
        isHidden = true
        setAccessibilityElement(true)
        setAccessibilityRole(.group)
        setAccessibilityLabel("安卓导航键")
    }

    required init?(coder: NSCoder) { fatalError() }

    private static func makeGlass(content: NSView) -> NSView {
        if #available(macOS 26.0, *) {
            let glass = NSGlassEffectView()
            glass.cornerRadius = 19
            glass.contentView = content
            return glass
        }
        let v = NSVisualEffectView()
        v.material = .hudWindow
        v.blendingMode = .withinWindow
        v.state = .active
        v.wantsLayer = true
        v.layer?.cornerRadius = 19
        v.layer?.masksToBounds = true
        v.addSubview(content)
        NSLayoutConstraint.activate([
            content.leadingAnchor.constraint(equalTo: v.leadingAnchor),
            content.trailingAnchor.constraint(equalTo: v.trailingAnchor),
            content.topAnchor.constraint(equalTo: v.topAnchor),
            content.bottomAnchor.constraint(equalTo: v.bottomAnchor),
        ])
        return v
    }

    private static func button(_ symbol: String, label: String, tip: String, target: AnyObject, action: Selector) -> NSButton {
        let config = NSImage.SymbolConfiguration(pointSize: 15, weight: .medium)
        let image = NSImage(systemSymbolName: symbol, accessibilityDescription: label)!.withSymbolConfiguration(config)!
        let b = NSButton(image: image, target: target, action: action)
        b.isBordered = false
        b.toolTip = tip
        b.setAccessibilityLabel(label)
        b.contentTintColor = .labelColor
        b.translatesAutoresizingMaskIntoConstraints = false
        NSLayoutConstraint.activate([
            b.widthAnchor.constraint(equalToConstant: 36),
            b.heightAnchor.constraint(equalToConstant: 30),
        ])
        return b
    }

    // MARK: - 显示 / 隐藏

    /// 鼠标在窗口里动了
    func pointerActivity() {
        guard isEnabled else { return }
        setShown(true, animated: true)
        scheduleHide()
    }

    /// 鼠标离开窗口 / 开始打字
    func dismiss() {
        hideWork?.cancel()
        if !hovering { setShown(false, animated: true) }
    }

    private func scheduleHide() {
        hideWork?.cancel()
        let work = DispatchWorkItem { [weak self] in
            guard let self, !self.hovering else { return }
            self.setShown(false, animated: true)
        }
        hideWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + Self.idleDelay, execute: work)
    }

    private func setShown(_ shown: Bool, animated: Bool) {
        if shown { isHidden = false }
        let target: CGFloat = shown ? 1 : 0
        guard alphaValue != target else { if !shown { isHidden = true }; return }
        if animated {
            NSAnimationContext.runAnimationGroup({ ctx in
                ctx.duration = shown ? 0.15 : 0.3
                animator().alphaValue = target
            }, completionHandler: { [weak self] in
                if !shown, self?.alphaValue == 0 { self?.isHidden = true }
            })
        } else {
            alphaValue = target
            isHidden = !shown
        }
    }

    // 鼠标停在胶囊上时保持显示
    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        trackingAreas.forEach(removeTrackingArea)
        addTrackingArea(NSTrackingArea(rect: bounds, options: [.mouseEnteredAndExited, .activeInKeyWindow, .inVisibleRect],
                                       owner: self, userInfo: nil))
    }

    override func mouseEntered(with event: NSEvent) {
        hovering = true
        hideWork?.cancel()
    }

    override func mouseExited(with event: NSEvent) {
        hovering = false
        scheduleHide()
    }

    @objc private func back() { onBack() }
    @objc private func home() { onHome() }
    @objc private func recents() { onRecents() }
}
