import AppKit

final class AppDelegate: NSObject, NSApplicationDelegate {
    private let monitor = DeviceMonitor.shared
    private var mirror: MirrorWindowController!
    private var observers: [NSObjectProtocol] = []

    func applicationDidFinishLaunching(_ notification: Notification) {
        Settings.registerDefaults()
        mirror = MirrorWindowController(monitor: monitor)
        buildMenu()

        monitor.onChange = { [weak self] list, error in
            Companion.setupIfNeeded(list)
            self?.mirror.devicesChanged(list, error: error)
        }
        let bridge = NotificationBridge.shared
        bridge.onActivate = { [weak self] in self?.openMirror() }
        bridge.isMirrorFrontmost = { [weak self] in
            NSApp.isActive && (self?.mirror.window?.isKeyWindow ?? false)
        }
        bridge.start()

        let nc = NotificationCenter.default
        observers.append(nc.addObserver(forName: .showPairingSheet, object: nil, queue: .main) { [weak self] _ in
            self?.mirror.showPairingSheet()
        })
        observers.append(nc.addObserver(forName: .disconnectDevice, object: nil, queue: .main) { [weak self] _ in
            self?.mirror.disconnect()
        })

        monitor.start()
        mirror.open()
        NSApp.activate()
    }

    /// 关窗口不退出：App 留在 Dock，点 Dock 图标重新打开镜像
    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { false }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        if !mirror.isActive { mirror.open() }
        return true
    }

    func applicationWillTerminate(_ notification: Notification) {
        mirror.close()
        monitor.stop()
    }

    func applicationDockMenu(_ sender: NSApplication) -> NSMenu? {
        let menu = NSMenu()
        menu.addItem(item("打开镜像", #selector(openMirror), target: self))
        menu.addItem(.separator())
        for item in modeItems(withShortcuts: false) { menu.addItem(item) }
        return menu
    }

    @objc private func openMirror() {
        if !mirror.isActive { mirror.open() }
        mirror.window?.makeKeyAndOrderFront(nil)
        NSApp.activate()
    }

    @objc private func openSettings() { SettingsWindowController.shared.show() }

    @objc private func showShortcuts() {
        let alert = NSAlert()
        alert.messageText = "键盘快捷键"
        alert.informativeText = """
        ⌘[　返回（也可以点右键）
        ⌘1　桌面
        ⌘2　后台
        ⌃⌘1 / ⌃⌘2 / ⌃⌘3　锁屏 / 完全镜像 / 大屏
        ⌘C ⌘X ⌘V ⌘A ⌘Z　在手机上拷贝、剪切、粘贴、全选、撤销
        ⌘← ⌘→　移到行首 / 行尾
        ⌘,　设置
        """
        alert.icon = NSImage(systemSymbolName: "keyboard", accessibilityDescription: nil)
        alert.runModal()
    }

    // MARK: - 菜单栏（顺序：App、编辑、显示、手机、窗口、帮助）

    private func item(_ title: String, _ action: Selector?, key: String = "",
                      modifiers: NSEvent.ModifierFlags = .command, target: AnyObject? = nil) -> NSMenuItem {
        let i = NSMenuItem(title: title, action: action, keyEquivalent: key)
        i.keyEquivalentModifierMask = modifiers
        i.target = target
        return i
    }

    private func modeItems(withShortcuts: Bool) -> [NSMenuItem] {
        ScrcpySession.Mode.allCases.enumerated().map { index, mode in
            let i = item(mode.statusName, #selector(MirrorWindowController.selectModeAction(_:)),
                         key: withShortcuts ? "\(index + 1)" : "", modifiers: [.control, .command], target: mirror)
            i.representedObject = mode.rawValue
            i.image = NSImage(systemSymbolName: mode.symbol, accessibilityDescription: nil)
            return i
        }
    }

    private func buildMenu() {
        let main = NSMenu()
        let appName = "Android Mirror"

        let app = NSMenu()
        app.addItem(item("关于 \(appName)", #selector(NSApplication.orderFrontStandardAboutPanel(_:))))
        app.addItem(.separator())
        app.addItem(item("设置…", #selector(openSettings), key: ",", target: self))
        app.addItem(.separator())
        let services = NSMenuItem(title: "服务", action: nil, keyEquivalent: "")
        let servicesMenu = NSMenu()
        services.submenu = servicesMenu
        NSApp.servicesMenu = servicesMenu
        app.addItem(services)
        app.addItem(.separator())
        app.addItem(item("隐藏 \(appName)", #selector(NSApplication.hide(_:)), key: "h"))
        app.addItem(item("隐藏其他", #selector(NSApplication.hideOtherApplications(_:)), key: "h", modifiers: [.command, .option]))
        app.addItem(item("全部显示", #selector(NSApplication.unhideAllApplications(_:))))
        app.addItem(.separator())
        app.addItem(item("退出 \(appName)", #selector(NSApplication.terminate(_:)), key: "q"))
        main.addItem(submenu(app, title: appName))

        // 编辑：动作发给第一响应者（镜像画面或设置里的输入框）
        let edit = NSMenu(title: "编辑")
        edit.addItem(item("撤销", Selector(("undo:")), key: "z"))
        edit.addItem(item("重做", Selector(("redo:")), key: "z", modifiers: [.command, .shift]))
        edit.addItem(.separator())
        edit.addItem(item("剪切", #selector(NSText.cut(_:)), key: "x"))
        edit.addItem(item("拷贝", #selector(NSText.copy(_:)), key: "c"))
        edit.addItem(item("粘贴", #selector(NSText.paste(_:)), key: "v"))
        edit.addItem(item("全选", #selector(NSText.selectAll(_:)), key: "a"))
        main.addItem(submenu(edit))

        let view = NSMenu(title: "显示")
        for i in modeItems(withShortcuts: true) { view.addItem(i) }
        view.addItem(.separator())
        view.addItem(item("隐藏工具栏", #selector(NSWindow.toggleToolbarShown(_:)), key: "t", modifiers: [.command, .option]))
        view.addItem(item("自定工具栏…", #selector(NSWindow.runToolbarCustomizationPalette(_:))))
        view.addItem(.separator())
        view.addItem(item("进入全屏幕", #selector(NSWindow.toggleFullScreen(_:)), key: "f", modifiers: [.command, .control]))
        main.addItem(submenu(view))

        let phone = NSMenu(title: "手机")
        phone.addItem(item("返回", #selector(MirrorWindowController.backAction), key: "[", target: mirror))
        phone.addItem(item("桌面", #selector(MirrorWindowController.homeAction), key: "1", target: mirror))
        phone.addItem(item("后台", #selector(MirrorWindowController.recentsAction), key: "2", target: mirror))
        phone.addItem(.separator())
        phone.addItem(item("打开镜像", #selector(openMirror), key: "n", target: self))
        phone.addItem(item("断开连接", #selector(MirrorWindowController.disconnectAction), target: mirror))
        phone.addItem(.separator())
        phone.addItem(item("配对新设备…", #selector(MirrorWindowController.showPairingSheet), target: mirror))
        main.addItem(submenu(phone))

        let window = NSMenu(title: "窗口")
        window.addItem(item("最小化", #selector(NSWindow.performMiniaturize(_:)), key: "m"))
        window.addItem(item("缩放", #selector(NSWindow.performZoom(_:))))
        window.addItem(item("关闭", #selector(NSWindow.performClose(_:)), key: "w"))
        window.addItem(.separator())
        window.addItem(item("前置全部窗口", #selector(NSApplication.arrangeInFront(_:))))
        main.addItem(submenu(window))
        NSApp.windowsMenu = window

        let help = NSMenu(title: "帮助")
        help.addItem(item("键盘快捷键", #selector(showShortcuts), target: self))
        help.addItem(item("配对帮助", #selector(MirrorWindowController.showPairingSheet), target: mirror))
        main.addItem(submenu(help))
        NSApp.helpMenu = help

        NSApp.mainMenu = main
    }

    private func submenu(_ menu: NSMenu, title: String? = nil) -> NSMenuItem {
        let i = NSMenuItem(title: title ?? menu.title, action: nil, keyEquivalent: "")
        i.submenu = menu
        return i
    }
}
