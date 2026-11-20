// Reserve the original bitmap font's exact geometry before its texture arrives.
// List recycling must not change intrinsic widths or select another font size.
private final class SVBitmapTextMetrics: NSObject, XMLParserDelegate {
    static let shared = SVBitmapTextMetrics()
    static let diagnostics = ProcessInfo.processInfo.environment["STARDUO_TEXT_UI_TEST"] == "1"
    private struct Glyph {
        let width: Int, height: Int, x: Int, y: Int, advance: Int
    }
    private var glyphs: [UInt16: Glyph] = [:]
    private var lineHeight = 16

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
        let control = wrap == 0 && ["A", "B", "X", "Y", "L", "R", "ZL", "ZR", "L3", "R3", "+", "−"].contains(text)
        return CGSize(width: min(4096, max(4, wrap > 0 ? wrap : width + (control ? 4 : 0))),
                      height: min(2048, max(4, height + (control ? 8 : 0))))
    }
}
