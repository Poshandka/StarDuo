// Reserve the original bitmap font's exact geometry before its texture arrives.
// List recycling must not change intrinsic widths or select another font size.
private final class SVBitmapTextMetrics: NSObject, XMLParserDelegate {
    static let shared = SVBitmapTextMetrics()
    static let diagnostics = ProcessInfo.processInfo.environment["STARDUO_TEXT_UI_TEST"] == "1"
    static let quantityStrip = "0 1 2 3 4 5 6 7 8 9 ×"
    struct QuantityGlyph {
        let image: CGImage
        let offset: CGFloat, advance: CGFloat
    }
    private struct Glyph {
        let width: Int, height: Int, x: Int, y: Int, advance: Int
    }
    private var glyphs: [UInt16: Glyph] = [:]
    private var lineHeight = 16
    private var stripImage: CGImage?
    private var stripGlyphs: [Character: QuantityGlyph] = [:]
    private(set) lazy var canComposeQuantities = Self.quantityStrip.utf16.allSatisfy { self.glyphs[$0] != nil }

    private override init() {
        super.init()
        let documents = FileManager.default.urls(for: .documentDirectory, in: .userDomainMask)[0]
        let candidates = [documents.appendingPathComponent("Game/Content/Fonts/Chinese.fnt"),
                          Bundle.main.bundleURL.appendingPathComponent("GameRuntime/Content/Fonts/Chinese.fnt")]
        for url in candidates {
            guard let parser = XMLParser(contentsOf: url) else { continue }
            parser.delegate = self
            if parser.parse(), !glyphs.isEmpty { break }
            glyphs.removeAll()
        }
    }

    func parser(_ parser: XMLParser, didStartElement name: String, namespaceURI: String?,
                qualifiedName: String?, attributes: [String: String] = [:]) {
        func value(_ key: String) -> Int { Int(attributes[key] ?? "") ?? 0 }
        if name == "common" { lineHeight = max(1, value("lineHeight")) }
        if name == "char", let code = UInt16(attributes["id"] ?? "") {
            glyphs[code] = Glyph(width: value("width"), height: value("height"),
                                 x: value("xoffset"), y: value("yoffset"), advance: value("xadvance"))
        }
    }

    func measure(_ text: String, wrap: Int = 0) -> CGSize {
        var x = 0, y = 0, width = 1, height = lineHeight
        for code in text.utf16 {
            if code == 10 || code == 94 { x = 0; y += lineHeight; continue }
            guard let glyph = glyphs[code] ?? glyphs[63] else { continue }
            if wrap > 0 && x > 0 && x + glyph.advance > wrap { x = 0; y += lineHeight }
            width = max(width, x + glyph.x + max(glyph.width, glyph.advance))
            height = max(height, y + glyph.y + glyph.height)
            x += glyph.advance
        }
        let control = wrap == 0 && stardewPadLegends.contains(text)
        return CGSize(width: min(4096, max(4, wrap > 0 ? wrap : width + (control ? 4 : 0))),
                      height: min(2048, max(4, height + (control ? 8 : 0))))
    }

    func quantityGlyphs(in image: CGImage) -> [Character: QuantityGlyph]? {
        if stripImage === image { return stripGlyphs.isEmpty ? nil : stripGlyphs }
        stripImage = image
        stripGlyphs.removeAll()
        let size = measure(Self.quantityStrip)
        guard canComposeQuantities, size.width == CGFloat(image.width), size.height == CGFloat(image.height) else { return nil }
        var pen = 0
        var result: [Character: QuantityGlyph] = [:]
        for code in Self.quantityStrip.utf16 {
            guard let glyph = glyphs[code] else { return nil }
            if code != 32 {
                let x = pen + glyph.x
                guard x >= 0, glyph.width > 0, x + glyph.width <= image.width,
                      let pixels = image.cropping(to: CGRect(x: x, y: 0, width: glyph.width, height: image.height)) else { return nil }
                result[Character(UnicodeScalar(code)!)] = QuantityGlyph(image: pixels, offset: CGFloat(glyph.x), advance: CGFloat(glyph.advance))
            }
            pen += glyph.advance
        }
        stripGlyphs = result
        return result
    }
}

// The companion can receive hundreds of stack changes while the player picks up loot.
// The host renders this strip once using the installed game font and its current ink.
private struct SVStackQuantity: View {
    @ObservedObject var model: StardewDuoModel
    @Environment(\.stardewTextScale) private var scale
    let value: String
    let height: CGFloat
    var fitWidth: CGFloat? = nil

    var body: some View {
        let font = SVBitmapTextMetrics.shared
        let strip = SVBitmapTextMetrics.quantityStrip
        let sheet = model.images["text/" + strip]
        let glyphs = sheet.flatMap { font.quantityGlyphs(in: $0) }
        if !font.canComposeQuantities || (sheet != nil && glyphs == nil) {
            SVText(model: model, value: value, height: height, fitWidth: fitWidth)
        } else {
            let size = font.measure(value)
            let glyphHeight = height * scale
            let factor = min(glyphHeight / size.height, (fitWidth ?? .infinity) / size.width)
            Group {
                if let glyphs {
                    Canvas { context, _ in
                        var x: CGFloat = 0
                        for character in value {
                            guard let glyph = glyphs[character] else { continue }
                            let image = Image(decorative: glyph.image, scale: 1).interpolation(.none)
                            context.draw(image, in: CGRect(x: (x + glyph.offset) * factor, y: 0,
                                width: CGFloat(glyph.image.width) * factor, height: CGFloat(glyph.image.height) * factor))
                            x += glyph.advance
                        }
                    }
                } else {
                    Text(verbatim: value).font(.system(size: size.height * factor * 0.72, weight: .medium))
                        .foregroundStyle(svInk).lineLimit(1).minimumScaleFactor(0.5)
                }
            }.frame(width: size.width * factor, height: size.height * factor).clipped()
                .frame(height: glyphHeight).accessibilityElement(children: .ignore).accessibilityLabel(value)
                .transaction { $0.animation = nil }
                .task { if model.images["text/" + strip] == nil { model.requestText(strip) } }
        }
    }
}
