import AppKit
import SwiftUI

/// 配对引导的数据：二维码配对（Pairing）+ 配对码配对。
final class PairingModel: ObservableObject {
    @Published private(set) var qrImage: NSImage?
    @Published var message: String?
    @Published var isError = false
    @Published var showCodeSheet = false
    @Published var codeAddress = ""
    @Published var code = ""
    @Published var codeBusy = false
    @Published var codeError: String?

    private var pairing: Pairing?
    private var discoverTimer: Timer?


    func start() {
        guard pairing == nil else { return }
        let p = Pairing()
        p.onPaired = { [weak self] address in
            self?.isError = false
            self?.message = "配对成功（\(address)），正在连接…"
        }
        p.onFailed = { [weak self] msg in
            self?.isError = true
            self?.message = "配对失败：\(msg)。请在手机上重新扫码。"
        }
        p.start()
        pairing = p
        qrImage = p.qrImage(size: 440)
        message = nil
    }

    func stop() {
        pairing?.stop()
        pairing = nil
        stopDiscovery()
    }

    // MARK: 配对码

    func openCodeSheet() {
        code = ""
        codeError = nil
        showCodeSheet = true
        // 手机打开「使用配对码配对设备」后会广播配对服务，自动填好地址
        discoverTimer?.invalidate()
        discoverTimer = Timer.scheduledTimer(withTimeInterval: 1.5, repeats: true) { [weak self] _ in
            DispatchQueue.global().async {
                let found = (try? MDNS.services())?.first { $0.type == "_adb-tls-pairing._tcp" }?.address
                DispatchQueue.main.async {
                    if let found, self?.codeAddress.isEmpty ?? false { self?.codeAddress = found }
                }
            }
        }
        discoverTimer?.fire()
    }

    func stopDiscovery() {
        discoverTimer?.invalidate()
        discoverTimer = nil
    }

    func submitCode() {
        let address = codeAddress.trimmingCharacters(in: .whitespaces)
        let code = self.code.trimmingCharacters(in: .whitespaces)
        guard !address.isEmpty, !code.isEmpty else { return }
        codeBusy = true
        codeError = nil
        DispatchQueue.global().async {
            let result = Pairing.pair(address: address, code: code)
            DispatchQueue.main.async {
                self.codeBusy = false
                switch result {
                case .success:
                    self.showCodeSheet = false
                    self.stopDiscovery()
                    self.isError = false
                    self.message = "配对成功（\(address)），正在连接…"
                case .failure(let error):
                    self.codeError = error.localizedDescription
                }
            }
        }
    }
}

/// 配对引导卡片：分步说明 + 二维码，扫不了码时可以用配对码。
struct PairingView: View {
    @ObservedObject var model: PairingModel
    var showsCloseButton = false
    var onClose: () -> Void = {}

    var body: some View {
        VStack(spacing: 18) {
            VStack(spacing: 6) {
                Image(systemName: "iphone.radiowaves.left.and.right")
                    .font(.system(size: 30)).foregroundStyle(.tint)
                Text("连接你的安卓手机").font(.title2.weight(.semibold))
                Text("手机和 Mac 需要连接同一个 Wi-Fi").font(.callout).foregroundStyle(.secondary)
            }

            HStack(alignment: .center, spacing: 22) {
                VStack(alignment: .leading, spacing: 12) {
                    Step(number: 1, text: "在手机上打开 **设置 → 系统 → 开发者选项**")
                    Step(number: 2, text: "点进 **无线调试**，打开开关")
                    Step(number: 3, text: "点 **使用二维码配对设备**，扫描右侧二维码")
                }
                .frame(maxWidth: 230, alignment: .leading)

                Group {
                    if let qr = model.qrImage {
                        Image(nsImage: qr).interpolation(.none).resizable()
                    } else {
                        ProgressView()
                    }
                }
                .frame(width: 150, height: 150)
                .padding(10)
                .background(.white, in: RoundedRectangle(cornerRadius: 14, style: .continuous))
                .accessibilityLabel("配对二维码")
            }

            if let message = model.message {
                Label(message, systemImage: model.isError ? "exclamationmark.circle.fill" : "checkmark.circle.fill")
                    .font(.callout)
                    .foregroundStyle(model.isError ? .red : .green)
            }

            Divider()

            HStack {
                Text("已经配对过？打开手机的「无线调试」即可自动连接。")
                    .font(.footnote).foregroundStyle(.secondary)
                Spacer(minLength: 12)
                Button("使用配对码…") { model.openCodeSheet() }
                if showsCloseButton {
                    Button("完成") { onClose() }.keyboardShortcut(.defaultAction)
                }
            }
        }
        .padding(26)
        .frame(width: 520)
        .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 20, style: .continuous))
        .shadow(color: .black.opacity(0.25), radius: 24, y: 10)
        .sheet(isPresented: $model.showCodeSheet, onDismiss: { model.stopDiscovery() }) {
            PairingCodeSheet(model: model)
        }
    }

    private struct Step: View {
        let number: Int
        let text: LocalizedStringKey

        var body: some View {
            HStack(alignment: .firstTextBaseline, spacing: 10) {
                Text("\(number)")
                    .font(.callout.weight(.semibold))
                    .frame(width: 22, height: 22)
                    .background(Circle().fill(.tint.opacity(0.18)))
                    .foregroundStyle(.tint)
                Text(text).font(.callout).fixedSize(horizontal: false, vertical: true)
            }
        }
    }
}

/// 配对码配对表单
private struct PairingCodeSheet: View {
    @ObservedObject var model: PairingModel
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text("使用配对码配对").font(.headline)
            Text("在手机的「无线调试」里点「使用配对码配对设备」，然后填入手机上显示的内容。")
                .font(.callout).foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            Form {
                TextField("IP 地址和端口", text: $model.codeAddress, prompt: Text("192.168.1.23:37011"))
                TextField("WLAN 配对码", text: $model.code, prompt: Text("6 位数字"))
            }
            if let error = model.codeError {
                Label(error, systemImage: "exclamationmark.circle.fill")
                    .font(.callout).foregroundStyle(.red)
                    .fixedSize(horizontal: false, vertical: true)
            }
            HStack {
                if model.codeBusy { ProgressView().controlSize(.small) }
                Spacer()
                Button("取消") { dismiss() }.keyboardShortcut(.cancelAction)
                Button("配对") { model.submitCode() }
                    .keyboardShortcut(.defaultAction)
                    .disabled(model.codeBusy || model.codeAddress.isEmpty || model.code.count < 6)
            }
        }
        .padding(22)
        .frame(width: 400)
    }
}
