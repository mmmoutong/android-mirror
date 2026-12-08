import AppKit
import SwiftUI

/// 标准 macOS 设置窗口：工具栏分页，标题等于当前页名，固定大小随页面变化，记住上次打开的页。
final class SettingsWindowController: NSWindowController {
    static let shared = SettingsWindowController()

    private let tabs = SettingsTabViewController()

    private init() {
        tabs.tabStyle = .toolbar
        tabs.transitionOptions = [.crossfade, .allowUserInteraction]
        tabs.addPane(GeneralPane(), label: "通用", symbol: "gearshape")
        tabs.addPane(DisplayPane(), label: "画面", symbol: "display")
        tabs.addPane(DevicePane(), label: "设备", symbol: "iphone")

        let window = NSWindow(contentViewController: tabs)
        window.styleMask = [.titled, .closable]
        window.isReleasedWhenClosed = false
        window.toolbarStyle = .preference
        super.init(window: window)
        tabs.selectedTabViewItemIndex = min(UserDefaults.standard.integer(forKey: Settings.Key.settingsPane), 2)
        tabs.syncTitle()
    }

    required init?(coder: NSCoder) { fatalError() }

    func show() {
        if window?.isVisible != true { window?.center() }
        showWindow(nil)
        window?.makeKeyAndOrderFront(nil)
        NSApp.activate()
    }

    /// 打开到指定页
    func show(pane index: Int) {
        tabs.selectedTabViewItemIndex = index
        show()
    }
}

private final class SettingsTabViewController: NSTabViewController {
    func addPane<V: View>(_ view: V, label: String, symbol: String) {
        let host = NSHostingController(rootView: view.frame(width: 500).fixedSize(horizontal: false, vertical: true))
        host.sizingOptions = .preferredContentSize
        host.title = label
        let item = NSTabViewItem(viewController: host)
        item.label = label
        item.image = NSImage(systemSymbolName: symbol, accessibilityDescription: label)
        addTabViewItem(item)
    }

    override func tabView(_ tabView: NSTabView, didSelect item: NSTabViewItem?) {
        super.tabView(tabView, didSelect: item)
        UserDefaults.standard.set(selectedTabViewItemIndex, forKey: Settings.Key.settingsPane)
        syncTitle()
    }

    func syncTitle() {
        let index = selectedTabViewItemIndex
        if tabViewItems.indices.contains(index) {
            view.window?.title = tabViewItems[index].label
        }
    }

    override func viewDidAppear() {
        super.viewDidAppear()
        syncTitle()
    }
}

// MARK: - 通用

private struct GeneralPane: View {
    @AppStorage(Settings.Key.startApp) private var startApp = "com.tencent.mm"
    @AppStorage(Settings.Key.showNotifications) private var showNotifications = true
    @AppStorage(Settings.Key.scrollSpeed) private var scrollSpeed = 1.0
    @State private var customApp = ""

    private enum StartChoice: String, CaseIterable { case wechat, none, custom }

    private var choice: Binding<StartChoice> {
        Binding(
            get: { startApp == "com.tencent.mm" ? .wechat : startApp.isEmpty ? .none : .custom },
            set: { c in
                switch c {
                case .wechat: startApp = "com.tencent.mm"
                case .none: startApp = ""
                case .custom: startApp = customApp.isEmpty ? "com." : customApp
                }
            })
    }

    var body: some View {
        Form {
            Section {
                Picker("连接后自动打开", selection: choice) {
                    Text("微信").tag(StartChoice.wechat)
                    Text("不打开").tag(StartChoice.none)
                    Divider()
                    Text("其他 App…").tag(StartChoice.custom)
                }
                if choice.wrappedValue == .custom {
                    TextField("App 包名", text: $startApp, prompt: Text("例如 org.telegram.messenger"))
                }
            } footer: {
                Text("锁屏模式和大屏模式下，连上手机后在虚拟屏上打开这个 App。")
            }

            Section {
                Toggle("在 Mac 上显示手机通知", isOn: $showNotifications)
            } footer: {
                Text("需要手机上安装 Mirror 助手（连接时会自动安装）。镜像窗口在最前面时不弹出。")
            }

            Section {
                LabeledContent("触控板滚动速度") {
                    Slider(value: $scrollSpeed, in: 0.5...2.0, step: 0.25) {
                        EmptyView()
                    } minimumValueLabel: {
                        Image(systemName: "tortoise").foregroundStyle(.secondary)
                    } maximumValueLabel: {
                        Image(systemName: "hare").foregroundStyle(.secondary)
                    }
                    .frame(width: 220)
                }
            }
        }
        .formStyle(.grouped)
        .onAppear { if choice.wrappedValue == .custom { customApp = startApp } }
    }
}

// MARK: - 画面

private struct DisplayPane: View {
    @AppStorage(Settings.Key.uiScale) private var uiScale = 1.0
    @AppStorage(Settings.Key.largeScale) private var largeScale = 0.6
    @AppStorage(Settings.Key.mirrorMaxSize) private var mirrorMaxSize = 0
    @AppStorage(Settings.Key.codec) private var codec = "h265"
    @AppStorage(Settings.Key.bitRateMbps) private var bitRate = 16
    @AppStorage(Settings.Key.maxFps) private var maxFps = 60

    var body: some View {
        Form {
            Section("锁屏模式") {
                LayoutRows(scale: $uiScale)
            }
            Section("大屏模式") {
                LayoutRows(scale: $largeScale)
            }
            Section {
                Picker("分辨率", selection: $mirrorMaxSize) {
                    Text("原始").tag(0)
                    Text("最长边 1080").tag(1080)
                    Text("最长边 720").tag(720)
                }
            } header: {
                Text("完全镜像")
            } footer: {
                Text("完全镜像显示的就是手机屏幕，布局跟手机一致。")
            }
            Section {
                Picker("编码", selection: $codec) {
                    Text("H.265").tag("h265")
                    Text("H.264").tag("h264")
                }
                .pickerStyle(.segmented)
                Picker("码率", selection: $bitRate) {
                    ForEach([4, 8, 12, 16, 24, 32], id: \.self) { Text("\($0) Mbps").tag($0) }
                }
                Picker("最高帧率", selection: $maxFps) {
                    ForEach([30, 60, 90, 120], id: \.self) { Text("\($0) fps").tag($0) }
                }
            } header: {
                Text("画质")
            } footer: {
                Text("H.265 在相同码率下更清晰；码率越高越清晰，但 Wi-Fi 信号差时更容易卡顿。")
            }
        }
        .formStyle(.grouped)
        .onChange(of: uiScale) { notify() }
        .onChange(of: largeScale) { notify() }
        .onChange(of: mirrorMaxSize) { notify() }
        .onChange(of: codec) { notify() }
        .onChange(of: bitRate) { notify() }
        .onChange(of: maxFps) { notify() }
    }

    private func notify() {
        NotificationCenter.default.post(name: .mirrorSettingsChanged, object: nil)
    }
}

/// 布局：手机 / 平板 两个预设 + 界面大小微调
private struct LayoutRows: View {
    @Binding var scale: Double

    private enum Layout: Hashable { case phone, tablet, custom }

    private var layout: Binding<Layout> {
        Binding(
            get: { abs(scale - 1.0) < 0.001 ? .phone : abs(scale - 0.6) < 0.001 ? .tablet : .custom },
            set: { l in
                if l == .phone { scale = 1.0 } else if l == .tablet { scale = 0.6 }
            })
    }

    var body: some View {
        Picker("布局", selection: layout) {
            Text("手机").tag(Layout.phone)
            Text("平板").tag(Layout.tablet)
            if layout.wrappedValue == .custom { Text("自定义").tag(Layout.custom) }
        }
        .pickerStyle(.segmented)
        LabeledContent("界面大小") {
            HStack {
                Slider(value: $scale, in: 0.4...1.5, step: 0.05)
                Text("\(Int((scale * 100).rounded()))%")
                    .monospacedDigit().foregroundStyle(.secondary).frame(width: 40, alignment: .trailing)
            }
            .frame(width: 240)
        }
    }
}

// MARK: - 设备

final class DeviceInfoModel: ObservableObject {
    struct Info {
        var name: String
        var android: String
        var connection: String
        var companion: String
    }

    @Published var info: Info?
    @Published var loading = false

    func load() {
        guard let device = DeviceMonitor.pick(DeviceMonitor.shared.devices) else {
            info = nil
            return
        }
        loading = true
        DispatchQueue.global().async {
            let s = device.serial
            let model = (try? ADB.shell("getprop ro.product.model", serial: s)) ?? device.model ?? s
            let release = (try? ADB.shell("getprop ro.build.version.release", serial: s)) ?? "?"
            let connection: String
            if device.isWireless {
                let ip = (try? ADB.shell("ip -4 -o addr show wlan0", serial: s))?
                    .split(separator: " ").first { $0.contains("/") }?.split(separator: "/").first.map(String.init)
                connection = "无线" + (ip.map { "（\($0)）" } ?? "")
            } else {
                connection = "USB"
            }
            let pkg = (try? ADB.shell("dumpsys package \(Companion.package) | grep versionName", serial: s)) ?? ""
            let version = pkg.components(separatedBy: "versionName=").dropFirst().first?
                .trimmingCharacters(in: .whitespacesAndNewlines)
            let info = Info(name: model.replacingOccurrences(of: "_", with: " "), android: "Android \(release)",
                            connection: connection, companion: version.map { "已安装 \($0)" } ?? "未安装")
            DispatchQueue.main.async {
                self.info = info
                self.loading = false
            }
        }
    }
}

extension Notification.Name {
    static let showPairingSheet = Notification.Name("showPairingSheet")
    static let disconnectDevice = Notification.Name("disconnectDevice")
}

private struct DevicePane: View {
    @StateObject private var model = DeviceInfoModel()

    var body: some View {
        Form {
            Section("当前设备") {
                if let info = model.info {
                    LabeledContent("型号", value: info.name)
                    LabeledContent("系统", value: info.android)
                    LabeledContent("连接方式", value: info.connection)
                } else if model.loading {
                    HStack { ProgressView().controlSize(.small); Text("正在读取…").foregroundStyle(.secondary) }
                } else {
                    Text("没有连接手机").foregroundStyle(.secondary)
                }
            }
            Section {
                LabeledContent("Mirror 助手", value: model.info?.companion ?? "—")
            } footer: {
                Text("Mirror 助手负责保持无线调试和转发通知，连接手机时会自动安装和更新。")
            }
            Section {
                HStack {
                    Button("配对新设备…") {
                        NotificationCenter.default.post(name: .showPairingSheet, object: nil)
                    }
                    Spacer()
                    Button("断开连接") {
                        NotificationCenter.default.post(name: .disconnectDevice, object: nil)
                        DispatchQueue.main.asyncAfter(deadline: .now() + 1) { model.load() }
                    }
                    .disabled(model.info == nil)
                }
            }
        }
        .formStyle(.grouped)
        .onAppear { model.load() }
    }
}
