import AppKit
import SwiftUI

/// 镜像窗口：一体化工具栏（设备名 + 状态 / 模式切换 / 设置）+ 画面 + 悬浮三键 + 状态浮层。
/// 同时管理会话生命周期、窗口尺寸与虚拟屏联动。
final class MirrorWindowController: NSWindowController, NSWindowDelegate, MirrorViewDelegate, NSMenuItemValidation {
    private let mirrorView = MirrorView(frame: .zero)
    private let capsule = NavCapsule(frame: .zero)
    private let toolbarController = MirrorToolbar()
    let uiState = MirrorUIState()
    private let pairingModel = PairingModel()
    private var overlay: OverlayHostingView<StatusOverlayView>!

    private let monitor: DeviceMonitor
    private var session: ScrcpySession?
    private var renderer: VideoRenderer?
    private var clipboard: ClipboardSync?
    private(set) var mode = Settings.mode
    private var codec = Settings.codec
    private var receivedFrame = false
    private var retryWork: DispatchWorkItem?
    private var resizeWork: DispatchWorkItem?
    private var restartWork: DispatchWorkItem?
    private var lastRequestedSize: (Int, Int)?
    private var deviceName: String?
    private var manuallyDisconnected = false
    private var observers: [NSObjectProtocol] = []
    private(set) var isActive = false

    var isStreaming: Bool { session != nil && receivedFrame }

    init(monitor: DeviceMonitor) {
        self.monitor = monitor
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 420, height: 680),
                              styleMask: [.titled, .closable, .miniaturizable, .resizable],
                              backing: .buffered, defer: false)
        window.toolbarStyle = .unified
        window.titleVisibility = .visible
        // 镜像窗口固定深色外观，和画面协调（类似 QuickTime Player）
        window.appearance = NSAppearance(named: .darkAqua)
        window.backgroundColor = .black
        window.minSize = NSSize(width: 340, height: 360)
        window.isReleasedWhenClosed = false
        window.collectionBehavior.insert(.fullScreenPrimary)
        window.tabbingMode = .disallowed
        super.init(window: window)
        window.delegate = self
        window.toolbar = toolbarController.toolbar
        window.setFrameAutosaveName("MirrorWindow")
        if !window.setFrameUsingName("MirrorWindow") { window.center() }
        // 恢复的位置可能来自旧版本布局，尺寸低于下限时手机编码器会拒绝
        var frame = window.frame
        if frame.width < window.minSize.width || frame.height < window.minSize.height {
            let top = frame.maxY
            frame.size = NSSize(width: max(frame.width, 420), height: max(frame.height, 680))
            frame.origin.y = top - frame.height
            window.setFrame(frame, display: false)
        }

        mirrorView.delegate = self
        setupLayout()
        setupCallbacks()
        setPhase(.connecting("正在查找手机…"))
    }

    required init?(coder: NSCoder) { fatalError() }

    // MARK: - 布局

    private func setupLayout() {
        guard let window else { return }
        let container = NSView()
        container.wantsLayer = true
        container.layer?.backgroundColor = NSColor.black.cgColor
        window.contentView = container

        overlay = OverlayHostingView(rootView: StatusOverlayView(state: uiState, pairing: pairingModel))
        overlay.passthrough = { [weak self] in !(self?.uiState.blocksInput ?? false) }

        for v in [mirrorView, overlay!, capsule] as [NSView] {
            v.translatesAutoresizingMaskIntoConstraints = false
            container.addSubview(v)
        }
        let top = (window.contentLayoutGuide as? NSLayoutGuide)?.topAnchor ?? container.topAnchor
        NSLayoutConstraint.activate([
            mirrorView.topAnchor.constraint(equalTo: top),
            mirrorView.leadingAnchor.constraint(equalTo: container.leadingAnchor),
            mirrorView.trailingAnchor.constraint(equalTo: container.trailingAnchor),
            mirrorView.bottomAnchor.constraint(equalTo: container.bottomAnchor),

            overlay.topAnchor.constraint(equalTo: mirrorView.topAnchor),
            overlay.leadingAnchor.constraint(equalTo: mirrorView.leadingAnchor),
            overlay.trailingAnchor.constraint(equalTo: mirrorView.trailingAnchor),
            overlay.bottomAnchor.constraint(equalTo: mirrorView.bottomAnchor),

            capsule.centerXAnchor.constraint(equalTo: mirrorView.centerXAnchor),
            capsule.bottomAnchor.constraint(equalTo: mirrorView.bottomAnchor, constant: -12),
        ])
    }

    private func setupCallbacks() {
        capsule.onBack = { [weak self] in self?.backAction() }
        capsule.onHome = { [weak self] in self?.homeAction() }
        capsule.onRecents = { [weak self] in self?.recentsAction() }

        toolbarController.onModeChange = { [weak self] in self?.setMode($0) }
        toolbarController.onSettings = { SettingsWindowController.shared.show() }

        uiState.onRetry = { [weak self] in
            self?.retryWork?.cancel()
            self?.connectIfPossible()
        }
        uiState.onReconnect = { [weak self] in self?.reconnect() }

        let nc = NotificationCenter.default
        observers.append(nc.addObserver(forName: .mirrorSettingsChanged, object: nil, queue: .main) { [weak self] _ in
            self?.scheduleRestart()
        })
    }

    // MARK: - 状态与标题

    private func setPhase(_ phase: MirrorUIState.Phase) {
        if phase == .pairing { pairingModel.start() } else { pairingModel.stop() }
        uiState.phase = phase
        capsule.isEnabled = (phase == .hidden)
        refreshTitle()
    }

    private func refreshTitle() {
        guard let window else { return }
        window.title = deviceName ?? Settings.lastDeviceName ?? "安卓手机"
        switch uiState.phase {
        case .hidden:
            let transport = (session.map { ADB.Device(serial: $0.serial, state: "", model: nil).isWireless } ?? true) ? "无线" : "USB"
            window.subtitle = "\(mode.statusName) · \(transport)"
        case .pairing: window.subtitle = "未连接"
        case .connecting: window.subtitle = "正在连接…"
        case .waitingAuthorization: window.subtitle = "等待手机授权"
        case .error: window.subtitle = "已断开 · 正在重连"
        case .disconnected: window.subtitle = "已断开"
        case .adbMissing: window.subtitle = "需要安装 adb"
        }
    }

    // MARK: - 打开 / 关闭

    func open() {
        isActive = true
        manuallyDisconnected = false
        showWindow(nil)
        window?.makeFirstResponder(mirrorView)
        toolbarController.select(mode)
        applyModeToWindow()
        connectIfPossible()
    }

    func windowWillClose(_ notification: Notification) {
        // 关窗口 = 断开，虚拟屏和上面的 App 随之销毁（scrcpy 默认 vd_destroy_content）
        isActive = false
        pairingModel.stop()
        endSession()
    }

    /// 手动断开：结束会话，不自动重连
    func disconnect() {
        guard isActive else { return }
        manuallyDisconnected = true
        endSession()
        setPhase(.disconnected)
    }

    func reconnect() {
        manuallyDisconnected = false
        connectIfPossible()
    }

    // MARK: - 设备 / 会话

    func devicesChanged(_ list: [ADB.Device], error: Error?) {
        guard isActive, session == nil else { return }
        connectIfPossible(list: list, error: error)
    }

    private func connectIfPossible(list: [ADB.Device]? = nil, error: Error? = nil) {
        guard isActive, session == nil, !manuallyDisconnected else { return }
        if let error {
            if case ADB.Failure.adbNotFound = error { setPhase(.adbMissing) }
            else { setPhase(.error(error.localizedDescription, retryAt: nil)) }
            return
        }
        let devices = list ?? monitor.devices
        guard let device = DeviceMonitor.pick(devices) else {
            setPhase(devices.contains { $0.state == "unauthorized" } ? .waitingAuthorization : .pairing)
            return
        }
        startSession(serial: device.serial, model: device.model)
    }

    private func scheduleRestart() {
        codec = Settings.codec
        restartWork?.cancel()
        let work = DispatchWorkItem { [weak self] in
            guard let self, self.isActive, self.session != nil else { return }
            self.endSession()
            self.connectIfPossible()
        }
        restartWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.8, execute: work)
    }

    private func startSession(serial: String, model: String?) {
        retryWork?.cancel()
        receivedFrame = false
        lastRequestedSize = nil
        let scale = window?.backingScaleFactor ?? 2
        var config = ScrcpySession.Config(mode: mode)
        config.codec = codec
        config.bitRate = Settings.bitRate
        config.maxFps = Settings.maxFps
        config.startApp = Settings.startApp
        config.imePolicy = Settings.imePolicy
        let uiScale = mode == .largeScreen ? Settings.largeScale : Settings.uiScale
        config.dpi = Int((160 * scale * uiScale).rounded())
        // 虚拟屏限制最长边，避免超出手机编码器能力
        config.maxSize = mode == .mirror ? Settings.mirrorMaxSize : 2560
        let px = displayPixelSize()
        config.displayWidth = px.0
        config.displayHeight = px.1

        let s = ScrcpySession(serial: serial, config: config)
        session = s
        Settings.lastSerial = serial
        let name = model?.replacingOccurrences(of: "_", with: " ") ?? serial
        setPhase(.connecting("正在连接 \(name)…"))

        s.callbacks.onStatus = { [weak self] text in
            DispatchQueue.main.async {
                guard let self, self.session === s, !self.receivedFrame else { return }
                self.setPhase(.connecting(text))
            }
        }
        s.callbacks.onConnected = { [weak self] name, codec in
            // 在视频线程：先建好渲染器，后续视频包直接送进去
            let r = VideoRenderer(codec: codec)
            r.onNeedKeyFrame = { [weak s] in s?.send(.resetVideo) }
            self?.renderer = r
            DispatchQueue.main.async {
                guard let self, self.session === s else { return }
                self.deviceName = name
                Settings.lastDeviceName = name
                self.mirrorView.setVideoLayer(r.layer)
                self.setPhase(.connecting("等待画面…"))
                let cb = ClipboardSync(send: { [weak s] in s?.send($0) })
                cb.start()
                self.clipboard = cb
            }
        }
        s.callbacks.onVideoSession = { [weak self] w, h, clientResized in
            DispatchQueue.main.async {
                guard let self, self.session === s else { return }
                self.mirrorView.frameSize = CGSize(width: w, height: h)
                self.videoSizeChanged(width: w, height: h, clientResized: clientResized)
            }
        }
        s.callbacks.onVideoPacket = { [weak self] data, isConfig, isKey in
            guard let self, self.session === s else { return }
            self.renderer?.handle(data, isConfig: isConfig, isKeyFrame: isKey)
            if !isConfig && !self.receivedFrame {
                self.receivedFrame = true
                DispatchQueue.main.async {
                    self.setPhase(.hidden)
                    NotificationBridge.shared.setMirroring(true)
                }
            }
        }
        s.callbacks.onDeviceMessage = { [weak self] msg in
            if case let .clipboard(text) = msg {
                DispatchQueue.main.async {
                    guard let self else { return }
                    if self.clipboard?.deviceClipboardChanged(text) == true {
                        self.uiState.showToast("doc.on.clipboard", "已拷贝到 Mac", duration: 1.2)
                    }
                }
            }
        }
        s.callbacks.onEnded = { [weak self] error in
            DispatchQueue.main.async { self?.sessionEnded(s, error: error) }
        }
        s.start()
    }

    private func sessionEnded(_ s: ScrcpySession, error: Error?) {
        guard session === s else { return }
        NSLog("[session] 结束：\(error.map { String(describing: $0) } ?? "无错误")，已收到画面 \(receivedFrame)")
        let hadFrame = receivedFrame
        teardown()
        guard isActive, !manuallyDisconnected else { return }

        // H.265 起不来时自动退回 H.264（MediaTek 编码器偶有不兼容）
        if !hadFrame && codec == .h265 {
            codec = .h264
            Settings.codec = .h264
            setPhase(.connecting("H.265 不可用，改用 H.264 重试…"))
            scheduleRetry(after: 0.5)
            return
        }
        let reason = error?.localizedDescription ?? "手机断开了连接。"
        setPhase(.error(reason, retryAt: Date().addingTimeInterval(3)))
        scheduleRetry(after: 3)
    }

    private func scheduleRetry(after seconds: Double) {
        retryWork?.cancel()
        let work = DispatchWorkItem { [weak self] in self?.connectIfPossible() }
        retryWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + seconds, execute: work)
    }

    private func teardown() {
        if session != nil { NotificationBridge.shared.setMirroring(false) }
        clipboard?.stop()
        clipboard = nil
        mirrorView.setVideoLayer(nil)
        mirrorView.frameSize = .zero
        renderer = nil
        session = nil
        capsule.isEnabled = false
    }

    private func endSession() {
        retryWork?.cancel()
        resizeWork?.cancel()
        let s = session
        teardown()
        s?.stop()
    }

    // MARK: - 模式与尺寸

    func setMode(_ newMode: ScrcpySession.Mode) {
        toolbarController.select(newMode)
        guard newMode != mode else { return }
        mode = newMode
        Settings.mode = mode
        let wasConnected = session != nil
        endSession()
        applyModeToWindow()
        if wasConnected || isActive { manuallyDisconnected = false; connectIfPossible() }
        uiState.showToast(newMode.symbol, newMode.statusName, duration: 1.5)
    }

    private func applyModeToWindow() {
        guard let window else { return }
        refreshTitle()
        guard mode.usesVirtualDisplay else { return }
        window.resizeIncrements = NSSize(width: 1, height: 1)
        if mode == .largeScreen {
            // 大屏模式：窗口至少放大到平板/桌面尺寸
            var frame = window.frame
            let target = NSSize(width: max(frame.width, 1000), height: max(frame.height, 700))
            if target != frame.size {
                frame.origin.y -= target.height - frame.height
                frame.size = target
                window.setFrame(frame, display: true, animate: true)
            }
        }
    }

    /// 画面区域的像素尺寸（对齐到 8），作为虚拟屏分辨率
    private func displayPixelSize() -> (Int, Int) {
        let size = mirrorView.bounds.size == .zero ? NSSize(width: 420, height: 640) : mirrorView.bounds.size
        let scale = window?.backingScaleFactor ?? 2
        // 手机编码器对过小的宽高直接报 unsupported width，下限取 480 像素
        func align(_ v: CGFloat) -> Int { max(480, Int(v * scale) / 8 * 8) }
        return (align(size.width), align(size.height))
    }

    private func videoSizeChanged(width: Int, height: Int, clientResized: Bool) {
        guard let window else { return }
        if mode == .mirror {
            // 完全镜像：画面区域按手机比例，窗口高度另加工具栏
            let chrome = window.frame.height - mirrorView.bounds.height
            let h = max(mirrorView.bounds.height, 400)
            let w = (h * CGFloat(width) / CGFloat(height)).rounded()
            var frame = window.frame
            let newHeight = h + chrome
            frame.origin.y += frame.height - newHeight // 保持窗口顶部位置不变
            frame.size = NSSize(width: max(w, window.minSize.width), height: newHeight)
            window.setFrame(frame, display: true, animate: false)
        } else if !clientResized {
            // 首次画面：如果手机给的尺寸和窗口不一致，请求一次缩放
            requestDisplayResize(immediate: true)
        }
    }

    /// 完全镜像模式下拖动窗口时保持画面比例（工具栏不参与比例）
    func windowWillResize(_ sender: NSWindow, to frameSize: NSSize) -> NSSize {
        let video = mirrorView.frameSize
        guard mode == .mirror, video.width > 0, video.height > 0, !sender.styleMask.contains(.fullScreen) else { return frameSize }
        let aspect = video.width / video.height
        let chrome = sender.frame.height - mirrorView.bounds.height
        let dw = abs(frameSize.width - sender.frame.width)
        let dh = abs(frameSize.height - sender.frame.height)
        if dw > dh {
            return NSSize(width: frameSize.width, height: (frameSize.width / aspect + chrome).rounded())
        }
        return NSSize(width: ((frameSize.height - chrome) * aspect).rounded(), height: frameSize.height)
    }

    func windowDidResize(_ notification: Notification) {
        if mode.usesVirtualDisplay { requestDisplayResize(immediate: false) }
    }

    func windowDidEndLiveResize(_ notification: Notification) {
        if mode.usesVirtualDisplay { requestDisplayResize(immediate: true) }
    }

    func windowDidChangeBackingProperties(_ notification: Notification) {
        // 拖到另一块分辨率不同的屏幕：DPI 变了，需要重建虚拟屏
        if mode.usesVirtualDisplay, session != nil { endSession(); connectIfPossible() }
    }

    private func requestDisplayResize(immediate: Bool) {
        guard session != nil, receivedFrame || immediate else { return }
        resizeWork?.cancel()
        let work = DispatchWorkItem { [weak self] in
            guard let self, let s = self.session else { return }
            let (w, h) = self.displayPixelSize()
            if let last = self.lastRequestedSize, last == (w, h) { return }
            let cur = self.mirrorView.frameSize
            if Int(cur.width) == w && Int(cur.height) == h { return }
            self.lastRequestedSize = (w, h)
            s.send(.resizeDisplay(width: UInt16(min(w, 4096)), height: UInt16(min(h, 4096))))
        }
        resizeWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + (immediate ? 0 : 0.15), execute: work)
    }

    // MARK: - 菜单命令

    @objc func backAction() { mirrorView.pressKey(AKey.back) }
    @objc func homeAction() { mirrorView.pressKey(AKey.home) }
    @objc func recentsAction() { mirrorView.pressKey(AKey.appSwitch) }
    @objc func disconnectAction() { disconnect() }
    @objc func selectModeAction(_ sender: NSMenuItem) {
        if let mode = ScrcpySession.Mode(rawValue: sender.representedObject as? String ?? "") {
            if !isActive { open() }
            setMode(mode)
        }
    }

    /// 配对新设备：以表单形式显示配对引导（不影响当前连接）
    @objc func showPairingSheet() {
        if !isActive { open() }
        guard let window, window.attachedSheet == nil else { return }
        let model = PairingModel()
        model.start()
        var sheetWindow: NSWindow?
        let view = PairingView(model: model, showsCloseButton: true) {
            model.stop()
            if let sheetWindow { window.endSheet(sheetWindow) }
        }
        let host = NSHostingController(rootView: view.padding(1))
        let sheet = NSWindow(contentViewController: host)
        sheetWindow = sheet
        window.beginSheet(sheet)
    }

    func validateMenuItem(_ item: NSMenuItem) -> Bool {
        switch item.action {
        case #selector(backAction), #selector(homeAction), #selector(recentsAction):
            return isStreaming
        case #selector(disconnectAction):
            return session != nil
        case #selector(selectModeAction(_:)):
            item.state = (item.representedObject as? String) == mode.rawValue ? .on : .off
            return true
        default:
            return true
        }
    }

    // MARK: - MirrorViewDelegate

    func mirrorView(_ view: MirrorView, send message: ControlMessage) {
        session?.send(message)
    }

    func mirrorView(_ view: MirrorView, insertText text: String) {
        let printableASCII = text.unicodeScalars.allSatisfy { $0.value >= 0x20 && $0.value < 0x7f }
        if printableASCII {
            session?.send(.injectText(text))
        } else {
            clipboard?.injectViaPaste(text)
        }
    }

    func mirrorViewPaste(_ view: MirrorView) {
        clipboard?.pasteMacClipboard()
    }

    func mirrorViewPointerMoved(_ view: MirrorView) { capsule.pointerActivity() }
    func mirrorViewPointerExited(_ view: MirrorView) { capsule.dismiss() }
    func mirrorViewDidType(_ view: MirrorView) { capsule.dismiss() }

    func mirrorView(_ view: MirrorView, didDropFiles urls: [URL]) {
        guard let s = session else { return }
        let serial = s.serial
        let ui = uiState
        ui.showToast("arrow.up.circle", "正在传送…", progress: 0, duration: 0)
        DispatchQueue.global().async {
            let result = FileDrop.transfer(urls, serial: serial, scan: { s.send(.scanFile(path: $0)) },
                                           progress: { index, total, name in
                DispatchQueue.main.async {
                    ui.showToast("arrow.up.circle", total > 1 ? "正在传送 \(index + 1)/\(total)：\(name)" : "正在传送 \(name)",
                                 progress: Double(index) / Double(max(total, 1)), duration: 0)
                }
            })
            DispatchQueue.main.async {
                ui.showToast(result.ok ? "checkmark.circle.fill" : "exclamationmark.triangle.fill", result.message,
                             duration: result.ok ? 2.5 : 5)
            }
        }
    }
}
