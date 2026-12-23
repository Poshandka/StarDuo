// Native Finder backdrop and a one-page, selectable PDF. Use the builder's
// public artwork only. The icons and their labels are real Finder items.
import AppKit

let args = CommandLine.arguments
let assets = URL(fileURLWithPath: args[1], isDirectory: true)
let output = URL(fileURLWithPath: args[2], isDirectory: true)
let version = args[3]
let guide = output.appendingPathComponent("首次打开指引.pdf")
let ink = 0x542816, brown = 0x79421e, green = 0x365a1e
func color(_ hex: Int) -> NSColor {
    NSColor(srgbRed: CGFloat(hex >> 16) / 255, green: CGFloat(hex >> 8 & 255) / 255,
            blue: CGFloat(hex & 255) / 255, alpha: 1)
}
func rect(_ x: Int, _ y: Int, _ w: Int, _ h: Int, _ hex: Int) {
    color(hex).setFill()
    NSRect(x: x, y: y, width: w, height: h).fill()
}
func text(_ title: String, _ x: Int, _ y: Int, _ size: CGFloat, _ hex: Int = ink,
          weight: NSFont.Weight = .semibold, center: Bool = false) {
    let style: [NSAttributedString.Key: Any] = [
        .font: NSFont.systemFont(ofSize: size, weight: weight), .foregroundColor: color(hex)]
    let str = title as NSString
    let measured = str.size(withAttributes: style)
    let left = CGFloat(x) - (center ? (measured.width / 2).rounded() : 0)
    str.draw(at: NSPoint(x: left, y: CGFloat(y) - (measured.height / 2).rounded()), withAttributes: style)
}
func art(_ name: String, _ x: Int, _ y: Int, _ w: Int, _ h: Int) {
    let image = NSImage(contentsOf: assets.appendingPathComponent(name + ".png"))!
    image.draw(in: NSRect(x: x, y: y, width: w, height: h), from: .zero, operation: .sourceOver,
               fraction: 1, respectFlipped: true, hints: [.interpolation: NSImageInterpolation.none.rawValue])
}
func draw(in ctx: CGContext, height: Int, scale: CGFloat = 1, _ body: () -> Void) {
    ctx.saveGState()
    ctx.scaleBy(x: scale, y: scale)
    ctx.translateBy(x: 0, y: CGFloat(height))
    ctx.scaleBy(x: 1, y: -1)
    ctx.interpolationQuality = .none
    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = NSGraphicsContext(cgContext: ctx, flipped: true)
    body()
    NSGraphicsContext.restoreGraphicsState()
    ctx.restoreGState()
}
func raster(_ filename: String, width: Int, height: Int, scale: Int, _ body: () -> Void) throws -> NSImage {
    let bmp = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: width * scale, pixelsHigh: height * scale,
        bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
        colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
    draw(in: NSGraphicsContext(bitmapImageRep: bmp)!.cgContext, height: height, scale: CGFloat(scale), body)
    bmp.size = NSSize(width: width, height: height)
    try bmp.representation(using: .png, properties: [:])!.write(to: output.appendingPathComponent(filename))
    let image = NSImage(size: bmp.size)
    image.addRepresentation(bmp)
    return image
}
func hero(_ heading: String) {
    art("farm", 0, 0, 720, 600)
    text(heading, 322, 103, 16, weight: .heavy, center: true)
    art("wood", 386, 91, 62, 24)
    text("v" + version, 417, 102, 14, weight: .bold, center: true)
}
func divider(_ y: Int) {
    rect(56, y, 608, 2, 0xcf8e44)
    rect(56, y + 2, 608, 2, 0xfff7d6)
}
func credit(_ y: Int) {
    art("sprout", 56, y - 11, 22, 22)
    text("by Poshanka", 85, y, 15)
    text("macOS 15+    ·    Apple 芯片与 Intel", 539, y, 14, brown, center: true)
}
func tile(_ x: Int, _ y: Int, _ w: Int, _ h: Int, _ border: Int, _ fill: Int) {
    for (inset, tone) in [(0, border), (2, fill)] {
        let a = x + inset, b = y + inset, dx = w - inset * 2, dy = h - inset * 2
        rect(a + 6, b, dx - 12, dy, tone)
        rect(a + 2, b + 2, dx - 4, dy - 4, tone)
        rect(a, b + 6, dx, dy - 12, tone)
    }
}
func spark(_ x: Int, _ y: Int) {
    rect(x - 6, y - 2, 12, 4, 0xe49126)
    rect(x - 2, y - 6, 4, 12, 0xe49126)
    rect(x - 2, y - 2, 4, 4, 0xfffbe1)
}
func arrow() {
    let colors = ["#":0x4b3219, "d":0x35612c, "g":0x639532, "l":0x9bc74b, "w":0xe3f881]
    let rows = [
        ".............##.......", ".............#l##.....", ".............#wwl#....",
        ".....#########wwll#...", ".....#wwwwwwwwlllgl#..", ".....#llllllllllgggl#.",
        ".....#ggggggggggggggd#", ".....#ddddddddggggdd#.", ".....#########gggdd#..",
        ".............#ggdd#...", ".............#gdd#....", ".............#d##.....",
        ".............##......."]
    for (y, line) in rows.enumerated() {
        for (x, byte) in line.enumerated() {
            if let tone = colors[String(byte)] { rect(320 + x * 4, 254 + y * 4, 4, 4, tone) }
        }
    }
    for x in [312, 328] { rect(x, 274, 8, 12, 0xb78238); rect(x, 274, 8, 6, 0xefba52) }
}
func installer() {
    hero("Mac 打包助手")
    // Some Finder windows show a tab bar. Extend the meadow for those that don't.
    NSGraphicsContext.saveGraphicsState()
    NSRect(x: 0, y: 600, width: 720, height: 60).clip()
    art("farm", 0, 60, 720, 600)
    NSGraphicsContext.restoreGraphicsState()
    art("panel", 28, 154, 664, 424)
    text("将左侧的助手拖到右侧文件夹", 360, 188, 21, weight: .bold, center: true)
    spark(198, 188); spark(522, 188)
    for x in [180, 540] {
        tile(x - 96, 214, 192, 160, 0xcc8542, 0xfff4ce)
        rect(x - 90, 216, 180, 4, 0xf4cf8b)
    }
    arrow()
    divider(394)
    text("从「应用程序」打开助手", 241, 426, 20, weight: .bold)
    text("若系统提示无法验证开发者，请先关闭提示。", 241, 462, 16, brown, weight: .medium)
    text("双击左侧的书，查看首次打开步骤。", 241, 491, 16, green)
    divider(520)
    credit(546)
}

// A leather field guide with a brass clasp, page edges and a bookmark.
func book() {
    tile(6, 3, 51, 55, 0x432a1f, 0x884522)
    tile(7, 43, 49, 14, 0x432a1f, 0xffda82)
    rect(12, 47, 41, 4, 0xfff1be); rect(13, 52, 39, 1, 0xc67533)
    rect(38, 50, 9, 12, 0x702829); rect(40, 50, 5, 10, 0xe75243)
    tile(6, 2, 51, 47, 0x432a1f, 0x21664c)
    rect(12, 4, 39, 2, 0x55a065)
    rect(18, 6, 1, 39, 0x143f34)
    rect(10, 6, 6, 40, 0x973f23); rect(11, 6, 2, 40, 0xd47338)
    for y in [9, 37] {
        rect(8, y, 9, 4, 0x713622); rect(8, y, 9, 2, 0xffcb5e)
        rect(23, y, 26, 1, 0xe4b555)
    }
    art("sprout", 24, 13, 22, 22)
    rect(51, 19, 9, 12, 0x53291f); rect(53, 21, 5, 8, 0xd98d3b)
    rect(53, 21, 5, 2, 0xffce51); rect(54, 24, 3, 3, 0x603222)
}

func firstLaunch() {
    hero("首次打开指引")
    for offset in [190, 380] {
        NSGraphicsContext.saveGraphicsState()
        NSRect(x: 0, y: offset + 210, width: 720, height: 390).clip()
        art("farm", 0, offset, 720, 600)
        NSGraphicsContext.restoreGraphicsState()
    }
    tile(28, 154, 664, 804, 0x68341e, 0xd88337)
    tile(34, 160, 652, 792, 0x9a5225, 0xffe6af)
    func step(_ n: Int, _ y: Int, _ title: String, _ lines: [String]) {
        tile(58, y - 16, 34, 34, 0x703716, 0xffbc49)
        text(String(n), 75, y, 19, weight: .bold, center: true)
        text(title, 108, y, 22, weight: .bold)
        for (i, line) in lines.enumerated() {
            text(line, 108, y + 36 + 27 * i, 16, brown, weight: .regular)
        }
    }
    step(1, 198, "核对下载的 DMG", [
        "请从 StarDuo 的 GitHub 发布页下载 Mac DMG。",
        "按项目里的 Mac 安装指南核对下载文件的 SHA-256。",
        "校验值一致只说明文件匹配，无法验证开发者的身份。"])
    step(2, 342, "拖到右侧文件夹，等拷贝完成", [
        "在安装窗口把左侧的助手拖入「应用程序」。若无写入权限，",
        "也可将整个 App 拖到自己的可写文件夹。等拷贝结束后推出磁盘，",
        "再打开刚刚拷贝的 StarDuo Builder.app。"])
    step(3, 486, "首次打开时，先看清系统提示", [
        "助手使用本地签名，未经 Apple 公证。若仅提示无法验证开发者",
        "或无法检查恶意软件，请先关闭提示。确认文件匹配且信任来源后，",
        "在下方位置核对应用名称，再按系统提示确认。"])
    tile(104, 594, 540, 52, 0xcb9044, 0xfff3ca)
    text("系统设置    →    隐私与安全性    →    仍要打开", 374, 620, 18, green, center: true)
    text("若没有该选项，请先核对提示原文。无需关闭系统安全保护。", 108, 668, 15, brown)
    step(4, 724, "选择自己的 Steam 游戏文件夹", [
        "在 Steam 的游戏属性中点「已安装文件 → 浏览」，将游戏目录拖入",
        "助手。选择「完整 IPA」或「Mac 桌面版」，留出至少 4 GB 空间。"])
    divider(810)
    text("请勿打开", 58, 844, 17, 0x932f16, weight: .bold)
    text("若校验失败，或系统提示已损坏、将损坏电脑或含有恶意软件，", 156, 844, 15, 0x932f16)
    text("请停止操作，重新核对来源和版本。", 156, 871, 15, 0x932f16)
    divider(899)
    credit(925)
}

for scale in [1, 2] {
    _ = try raster(scale == 1 ? "Install.png" : "Install@2x.png",
                   width: 720, height: 660, scale: scale, installer)
}
var box = CGRect(x: 0, y: 0, width: 720, height: 980)
let pdf = CGContext(guide as CFURL, mediaBox: &box, [kCGPDFContextTitle: "StarDuo · Mac 首次打开指引"] as CFDictionary)!
pdf.beginPDFPage(nil)
draw(in: pdf, height: 980, firstLaunch)
pdf.endPDFPage()
pdf.closePDF()
let cover = try raster("Book.png", width: 80, height: 80, scale: 8) {
    NSGraphicsContext.current!.cgContext.translateBy(x: 8, y: 8)
    book()
}
precondition(NSWorkspace.shared.setIcon(cover, forFile: guide.path, options: []), "Guide icon failed")
