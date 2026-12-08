import AppKit

/// 镜像窗口的一体化工具栏：中间是模式切换，右侧是设置。
/// 标题（设备名）和副标题（状态）由窗口自己显示在左侧。
final class MirrorToolbar: NSObject, NSToolbarDelegate {
    static let modeItem = NSToolbarItem.Identifier("mode")
    static let settingsItem = NSToolbarItem.Identifier("settings")

    let toolbar = NSToolbar(identifier: "MirrorToolbar")
    var onModeChange: (ScrcpySession.Mode) -> Void = { _ in }
    var onSettings: () -> Void = {}
    private var modeGroup: NSToolbarItemGroup?

    override init() {
        super.init()
        toolbar.delegate = self
        toolbar.displayMode = .iconOnly
        toolbar.allowsUserCustomization = true
        toolbar.autosavesConfiguration = true
        toolbar.centeredItemIdentifiers = [Self.modeItem]
    }

    func select(_ mode: ScrcpySession.Mode) {
        modeGroup?.selectedIndex = ScrcpySession.Mode.allCases.firstIndex(of: mode) ?? 0
    }

    func toolbarDefaultItemIdentifiers(_ toolbar: NSToolbar) -> [NSToolbarItem.Identifier] {
        [.flexibleSpace, Self.modeItem, .flexibleSpace, Self.settingsItem]
    }

    func toolbarAllowedItemIdentifiers(_ toolbar: NSToolbar) -> [NSToolbarItem.Identifier] {
        [Self.modeItem, Self.settingsItem, .flexibleSpace, .space]
    }

    func toolbar(_ toolbar: NSToolbar, itemForItemIdentifier id: NSToolbarItem.Identifier,
                 willBeInsertedIntoToolbar flag: Bool) -> NSToolbarItem? {
        switch id {
        case Self.modeItem:
            let modes = ScrcpySession.Mode.allCases
            let group = NSToolbarItemGroup(itemIdentifier: id, titles: modes.map(\.title),
                                           selectionMode: .selectOne, labels: modes.map(\.title),
                                           target: self, action: #selector(modeChanged(_:)))
            group.label = "模式"
            group.paletteLabel = "显示模式"
            group.toolTip = "锁屏：手机可以锁屏放一边 · 完全镜像：和手机画面一样 · 大屏：平板布局"
            group.selectedIndex = modes.firstIndex(of: Settings.mode) ?? 0
            modeGroup = group
            return group
        case Self.settingsItem:
            let item = NSToolbarItem(itemIdentifier: id)
            item.label = "设置"
            item.paletteLabel = "设置"
            item.toolTip = "设置（⌘,）"
            item.image = NSImage(systemSymbolName: "gearshape", accessibilityDescription: "设置")
            item.isBordered = true
            item.target = self
            item.action = #selector(settings)
            return item
        default:
            return nil
        }
    }

    @objc private func modeChanged(_ sender: NSToolbarItemGroup) {
        let modes = ScrcpySession.Mode.allCases
        guard modes.indices.contains(sender.selectedIndex) else { return }
        onModeChange(modes[sender.selectedIndex])
    }

    @objc private func settings() { onSettings() }
}
