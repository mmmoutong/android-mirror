import Foundation
import UniformTypeIdentifiers

/// 拖入窗口的文件：
/// - 图片/视频 → /sdcard/Pictures/AndroidMirror/，并通知相册入库（微信相册可直接选到）
/// - APK → adb install
/// - 其他 → /sdcard/Download/
enum FileDrop {
    static let mediaDir = "/sdcard/Pictures/AndroidMirror"
    static let downloadDir = "/sdcard/Download"

    /// 在后台线程执行，返回是否全部成功和给用户看的结果描述。
    static func transfer(_ urls: [URL], serial: String, scan: (String) -> Void,
                         progress: (_ index: Int, _ total: Int, _ name: String) -> Void) -> (ok: Bool, message: String) {
        var ok = 0
        var failures: [String] = []
        for (i, url) in urls.enumerated() {
            let name = url.lastPathComponent
            progress(i, urls.count, name)
            do {
                let type = UTType(filenameExtension: url.pathExtension.lowercased())
                if url.pathExtension.lowercased() == "apk" {
                    try ADB.check(["install", "-r", url.path], serial: serial, timeout: 300)
                } else if let type, type.conforms(to: .image) || type.conforms(to: .movie) {
                    _ = try? ADB.shell("mkdir -p \(mediaDir)", serial: serial)
                    let dest = "\(mediaDir)/\(name)"
                    try ADB.check(["push", url.path, dest], serial: serial, timeout: 300)
                    scan(dest)
                } else {
                    let dest = "\(downloadDir)/\(name)"
                    try ADB.check(["push", url.path, dest], serial: serial, timeout: 300)
                    scan(dest)
                }
                ok += 1
            } catch {
                failures.append("\(name)：\(error.localizedDescription)")
            }
        }
        if failures.isEmpty {
            return (true, ok == 1 ? "已传到手机：\(urls[0].lastPathComponent)" : "已传到手机：\(ok) 个文件")
        }
        return (false, "传送失败：" + failures.joined(separator: "；"))
    }
}
