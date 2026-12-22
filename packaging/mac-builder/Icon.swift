import AppKit

// A small sprout growing out of a shipping crate. All geometry is on a 32-unit grid.
let iconset = URL(fileURLWithPath: CommandLine.arguments[1])
for size in [16,32,128,256,512] {
    for scale in [1,2] {
        let n = size * scale
        let bitmap = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: n, pixelsHigh: n,
            bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
            colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: bitmap)
        let c = NSGraphicsContext.current!.cgContext
        c.scaleBy(x: CGFloat(n)/32, y: CGFloat(n)/32)
        func color(_ rgb: Int) -> CGColor {
            CGColor(red: CGFloat(rgb >> 16)/255, green: CGFloat(rgb >> 8 & 255)/255, blue: CGFloat(rgb & 255)/255, alpha: 1)
        }
        func block(_ x: Int,_ y: Int,_ w: Int,_ h: Int,_ rgb: Int) {
            c.setFillColor(color(rgb))
            c.fill(CGRect(x: x,y: 32-y-h,width:w,height:h))
        }
        c.addPath(CGPath(roundedRect: CGRect(x: 2, y: 2, width: 28, height: 28), cornerWidth: 6, cornerHeight: 6, transform: nil))
        c.clip()
        block(0,0,32,32,0x125849)
        block(0,0,32,25,0x19745d)
        block(0,0,32,15,0x21826d)
        let dark = 0x4b3027
        block(7,15,18,12,dark)
        block(6,13,20,5,dark)
        block(7,14,18,2,0xffcb67)
        block(7,16,18,1,0xcd6d36)
        block(8,18,16,8,0xf09948)
        block(8,18,16,1,0xaa5632)
        block(8,25,16,1,0xbf612f)
        for x in [10,14,17,21] { block(x,19,1,6,0xd7733b) }
        block(13,14,6,6,dark)
        block(14,15,4,4,0xf9b738)
        block(15,16,2,2,dark)
        for x in [9,22] { block(x,20,1,1,dark); block(x,23,1,1,dark) }
        block(15,10,2,4,0x383f27)
        block(16,10,1,4,0xbee65a)
        block(9,7,5,4,0x78bf43)
        block(12,9,4,3,0x78bf43)
        block(9,7,4,1,0xd2f77b)
        block(10,8,4,1,0xa3df52)
        block(17,7,5,4,0x87c842)
        block(19,5,5,4,0xb8e254)
        block(19,5,5,1,0xeffb91)
        block(17,7,4,1,0xd3f378)
        block(6,10,1,1,0xfff4bd)
        block(25,9,1,3,0xfff4bd)
        block(24,10,3,1,0xfff4bd)
        NSGraphicsContext.restoreGraphicsState()
        let name = "icon_\(size)x\(size)" + (scale == 2 ? "@2x" : "") + ".png"
        try bitmap.representation(using: .png, properties: [:])!.write(to: iconset.appendingPathComponent(name))
    }
}
