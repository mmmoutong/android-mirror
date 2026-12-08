// 生成 App 图标：scripts/make-icon.swift <输出目录>
// 绿色圆角底 + 白色手机 + 镜像箭头，输出 AppIcon.iconset（再用 iconutil 转成 .icns）
import AppKit

let outDir = URL(fileURLWithPath: CommandLine.arguments.count > 1 ? CommandLine.arguments[1] : "AppIcon.iconset")
try? FileManager.default.createDirectory(at: outDir, withIntermediateDirectories: true)

func render(_ px: Int) -> Data {
    let size = CGFloat(px)
    let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: px, pixelsHigh: px, bitsPerSample: 8,
                               samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
                               colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: rep)

    // macOS 图标网格：内容约占 80%，留出阴影边距
    let inset = size * 0.1
    let rect = NSRect(x: inset, y: inset, width: size - inset * 2, height: size - inset * 2)
    let radius = rect.width * 0.225
    let shadow = NSShadow()
    shadow.shadowBlurRadius = size * 0.02
    shadow.shadowOffset = NSSize(width: 0, height: -size * 0.01)
    shadow.shadowColor = NSColor.black.withAlphaComponent(0.3)
    shadow.set()
    let bg = NSBezierPath(roundedRect: rect, xRadius: radius, yRadius: radius)
    NSGradient(starting: NSColor(red: 0.30, green: 0.78, blue: 0.42, alpha: 1),
               ending: NSColor(red: 0.12, green: 0.52, blue: 0.27, alpha: 1))!.draw(in: bg, angle: -90)
    NSShadow().set()

    // 白色手机符号
    let config = NSImage.SymbolConfiguration(pointSize: rect.height * 0.5, weight: .medium)
        .applying(.init(paletteColors: [.white]))
    if let phone = NSImage(systemSymbolName: "iphone.radiowaves.left.and.right", accessibilityDescription: nil)?
        .withSymbolConfiguration(config) {
        let s = phone.size
        let scale = min(rect.width * 0.62 / s.width, rect.height * 0.62 / s.height)
        let w = s.width * scale, h = s.height * scale
        phone.draw(in: NSRect(x: rect.midX - w / 2, y: rect.midY - h / 2, width: w, height: h))
    }

    NSGraphicsContext.restoreGraphicsState()
    return rep.representation(using: .png, properties: [:])!
}

for base in [16, 32, 128, 256, 512] {
    try! render(base).write(to: outDir.appendingPathComponent("icon_\(base)x\(base).png"))
    try! render(base * 2).write(to: outDir.appendingPathComponent("icon_\(base)x\(base)@2x.png"))
}
print("icon ok")
