import AppKit
import SwiftUI

/// 镜像窗口里叠在画面上的界面状态：引导/连接/出错卡片 + 顶部临时提示（HUD）。
final class MirrorUIState: ObservableObject {
    enum Phase: Equatable {
        /// 画面正常显示，不盖任何卡片
        case hidden
        /// 没找到手机：显示配对引导
        case pairing
        /// 连接中 / 等待画面（不确定时长，转圈）
        case connecting(String)
        /// 等手机上点「允许」
        case waitingAuthorization
        /// 出错，自动重试（retryAt 用于倒计时）
        case error(String, retryAt: Date?)
        /// 用户手动断开
        case disconnected
        /// 没装 adb
        case adbMissing
    }

    struct Toast: Equatable {
        var symbol: String
        var text: String
        /// 0...1 显示确定进度条；nil 不显示
        var progress: Double?
    }

    @Published var phase: Phase = .connecting("正在查找手机…")
    @Published var toast: Toast?

    var onRetry: () -> Void = {}
    var onReconnect: () -> Void = {}

    private var toastWork: DispatchWorkItem?

    /// 显示一条临时提示；duration 为 0 表示一直显示（直到下一条）
    func showToast(_ symbol: String, _ text: String, progress: Double? = nil, duration: Double = 2) {
        toastWork?.cancel()
        withAnimation(.easeOut(duration: 0.2)) { toast = Toast(symbol: symbol, text: text, progress: progress) }
        guard duration > 0 else { return }
        let work = DispatchWorkItem { [weak self] in
            withAnimation(.easeIn(duration: 0.3)) { self?.toast = nil }
        }
        toastWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + duration, execute: work)
    }

    var blocksInput: Bool { phase != .hidden }
}

struct StatusOverlayView: View {
    @ObservedObject var state: MirrorUIState
    @ObservedObject var pairing: PairingModel

    var body: some View {
        ZStack {
            if state.phase != .hidden {
                Color.black.opacity(0.35).ignoresSafeArea()
                card
                    .padding(24)
                    .transition(.opacity.combined(with: .scale(scale: 0.98)))
            }
            VStack {
                if let toast = state.toast {
                    ToastView(toast: toast)
                        .padding(.top, 14)
                        .transition(.move(edge: .top).combined(with: .opacity))
                }
                Spacer()
            }
        }
        .animation(.easeInOut(duration: 0.2), value: state.phase)
    }

    @ViewBuilder private var card: some View {
        switch state.phase {
        case .hidden:
            EmptyView()
        case .pairing:
            PairingView(model: pairing)
        case .connecting(let text):
            StatusCard {
                ProgressView().controlSize(.large)
                Text(text).font(.headline)
            }
        case .waitingAuthorization:
            StatusCard {
                Image(systemName: "hand.tap").font(.system(size: 36)).foregroundStyle(.secondary)
                Text("请在手机上允许调试").font(.headline)
                Text("手机屏幕上会弹出「允许调试吗？」，勾选「一律允许」后点「允许」。")
                    .font(.callout).foregroundStyle(.secondary).multilineTextAlignment(.center)
            }
        case .error(let message, let retryAt):
            StatusCard {
                Image(systemName: "exclamationmark.triangle.fill")
                    .font(.system(size: 34)).foregroundStyle(.yellow)
                Text("连接已断开").font(.headline)
                Text(message).font(.callout).foregroundStyle(.secondary)
                    .multilineTextAlignment(.center).lineLimit(4)
                if let retryAt {
                    TimelineView(.periodic(from: .now, by: 1)) { context in
                        let left = max(0, Int(retryAt.timeIntervalSince(context.date).rounded(.up)))
                        Text(left > 0 ? "\(left) 秒后自动重连" : "正在重连…")
                            .font(.footnote).foregroundStyle(.tertiary)
                    }
                }
                Button("立即重试") { state.onRetry() }
                    .buttonStyle(.borderedProminent)
                    .keyboardShortcut(.defaultAction)
            }
        case .disconnected:
            StatusCard {
                Image(systemName: "pause.circle").font(.system(size: 36)).foregroundStyle(.secondary)
                Text("已断开连接").font(.headline)
                Button("重新连接") { state.onReconnect() }
                    .buttonStyle(.borderedProminent)
                    .keyboardShortcut(.defaultAction)
            }
        case .adbMissing:
            AdbMissingCard()
        }
    }
}

/// 居中的材质卡片
struct StatusCard<Content: View>: View {
    @ViewBuilder var content: Content

    var body: some View {
        VStack(spacing: 12) { content }
            .padding(.horizontal, 28)
            .padding(.vertical, 24)
            .frame(maxWidth: 360)
            .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 18, style: .continuous))
            .shadow(color: .black.opacity(0.25), radius: 20, y: 8)
    }
}

private struct AdbMissingCard: View {
    private let command = "brew install --cask android-platform-tools"
    @State private var copied = false

    var body: some View {
        StatusCard {
            Image(systemName: "shippingbox").font(.system(size: 34)).foregroundStyle(.secondary)
            Text("需要安装 Android 平台工具").font(.headline)
            Text("Android Mirror 通过 adb 连接手机。在「终端」中运行：")
                .font(.callout).foregroundStyle(.secondary).multilineTextAlignment(.center)
            Text(command)
                .font(.system(.callout, design: .monospaced))
                .textSelection(.enabled)
                .padding(8)
                .frame(maxWidth: .infinity)
                .background(.quaternary, in: RoundedRectangle(cornerRadius: 8))
            Button(copied ? "已拷贝" : "拷贝命令") {
                NSPasteboard.general.clearContents()
                NSPasteboard.general.setString(command, forType: .string)
                copied = true
            }
        }
    }
}

/// 顶部临时提示：浮在画面上的玻璃胶囊
private struct ToastView: View {
    let toast: MirrorUIState.Toast

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 8) {
                Image(systemName: toast.symbol)
                Text(toast.text).lineLimit(2)
            }
            .font(.callout.weight(.medium))
            if let progress = toast.progress {
                ProgressView(value: progress).progressViewStyle(.linear).frame(width: 200)
            }
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 10)
        .modifier(GlassCapsule())
        .environment(\.colorScheme, .dark)
    }
}

/// macOS 26+ 用 Liquid Glass，更早的系统用标准材质
struct GlassCapsule: ViewModifier {
    func body(content: Content) -> some View {
        if #available(macOS 26.0, *) {
            content.glassEffect(.regular, in: Capsule())
        } else {
            content.background(.ultraThinMaterial, in: Capsule())
        }
    }
}

/// 叠在画面上的 SwiftUI 宿主：没有卡片时鼠标事件穿透给下面的 MirrorView
final class OverlayHostingView<Content: View>: NSHostingView<Content> {
    var passthrough: () -> Bool = { true }

    required init(rootView: Content) {
        super.init(rootView: rootView)
        // 浮层只跟随画面大小，不能反过来用 SwiftUI 的尺寸约束窗口（否则空浮层会把窗口压成 0 宽）
        sizingOptions = []
    }

    @MainActor required dynamic init?(coder: NSCoder) { fatalError() }

    override func hitTest(_ point: NSPoint) -> NSView? {
        passthrough() ? nil : super.hitTest(point)
    }

    override var acceptsFirstResponder: Bool { false }
}
