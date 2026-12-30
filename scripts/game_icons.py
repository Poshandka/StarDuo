"""Generate the iOS icons from the same local Steam pixels on Mac and Windows."""
from pathlib import Path
import os
import struct
import subprocess
import sys
import zlib

SIZES = {120: 'AppIcon60x60@2x.png', 180: 'AppIcon60x60@3x.png',
         152: 'AppIcon76x76@2x~ipad.png', 167: 'AppIcon83.5x83.5@2x~ipad.png'}
PNG = b'\x89PNG\r\n\x1a\n'

# Reuse the wiki's pinned, local XNB reader. No npm, network or platform-specific imaging API.
READ_TEXTURES = """
import { readFile } from 'node:fs/promises';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
const [content, xnb, mode] = process.argv.slice(2);
console.info = console.debug = console.log = () => {};
const load = file => import(pathToFileURL(join(xnb, 'dist', file)));
const core = await load('core/xnb-core.module.js');
core.setReaders(await load('readers/xnb-readers.module.js'));
for (const [name, w, h] of [['LooseSprites/yellowLettersLogo', 228, 104],
                              ['Minigames/Clouds', 512, 1002], ['LooseSprites/Cursors', 704, 2256]]) {
    const file = await readFile(join(content, name + '.xnb'));
    const tex = core.bufferToXnb(file.buffer.slice(file.byteOffset, file.byteOffset + file.byteLength)).content.export;
    if (tex.data.length !== 4*tex.width*tex.height || tex.width < w || tex.height < h ||
        (mode !== '--custom-content' && (tex.width !== w || tex.height !== h)))
        throw Error('Unexpected Steam texture: ' + name);
    // Some replacements extend the sheet. Read only the original rectangle
    // for the generated icon, leaving the full in-game XNB untouched.
    if (tex.width === w) process.stdout.write(tex.data.subarray(0, 4*w*h));
    else for (let y = 0; y < h; ++y)
        process.stdout.write(tex.data.subarray(4*y*tex.width, 4*(y*tex.width+w)));
}
"""


def title_icon(node, xnb, content, *, custom_content=False):
    options = ['--custom-content'] if custom_content else []
    raw = subprocess.check_output([node, '--input-type=module', '-', content, xnb, *options], input=READ_TEXTURES.encode())
    split = 228*104*4
    end = split + 512*1002*4
    if len(raw) != end + 704*2256*4:
        raise ValueError('The local Steam textures were not decoded correctly.')
    logo, clouds, hills = raw[:split], raw[split:end], raw[end:]
    # Work in game pixels. A single square viewport keeps the title and horizon in the same place.
    rgb = bytearray()
    sky = [(0, (16, 32, 91)), (42, (2, 80, 150)), (110, (8, 132, 250)),
           (149, (85, 193, 248)), (193, (105, 245, 226)), (225, (182, 255, 222)), (256, (182, 255, 222))]
    for (top, a), (bottom, b) in zip(sky, sky[1:]):
        for y in range(top, bottom):
            rgb.extend(bytes((l*(bottom-y)+r*(y-top))//(bottom-top) for l, r in zip(a, b))*256)

    def blend(x, y, colour, opacity):
        offset = (y*256+x)*3
        for channel in range(3):
            rgb[offset+channel] = (rgb[offset+channel]*(255-opacity)+colour[channel]*opacity+127)//255

    seed = 207
    for i in range(46):
        seed = (1664525*seed+1013904223) & 0xffffffff
        x, y = 2 + (seed >> 16) % 252, 2 + (seed & 0xffff) % 68
        blend(x, y, b'\xff'*3, 40+i%7*9)
        if i%11 == 0:
            for dx, dy in ((0, 0), (-1, 0), (1, 0), (0, -1), (0, 1)):
                blend(x+dx, y+dy, b'\xff'*3, 170 if dx == dy else 78)

    def sprite(data, stride, sx, sy, width, height, dx, dy, tint=None, opacity=255):
        for y in range(max(-dy, 0), min(height, 256-dy)):
            pos = ((sy+y)*stride+sx)*4
            for x in range(max(-dx, 0), min(width, 256-dx)):
                index = pos+x*4
                alpha = data[index+3]*opacity//255
                if alpha:
                    blend(x+dx, y+dy, tint or data[index:index+3], alpha)

    sprite(clouds, 512, 0, 0, 512, 338, -455, 91, opacity=190)
    sprite(clouds, 512, 0, 0, 512, 338, 172, 87, opacity=180)
    sprite(clouds, 512, 0, 470, 150, 70, -48, 181, opacity=184)
    sprite(clouds, 512, 0, 470, 150, 70, 170, 176, opacity=184)
    sprite(hills, 704, 130, 886, 256, 55, 0, 207, (62, 120, 164), 200)
    sprite(hills, 704, 55, 737, 256, 52, 0, 204)
    sprite(hills, 704, 55, 737, 256, 52, 0, 204, (13, 86, 158), 75)
    sprite(logo, 228, 0, 0, 228, 104, 9, 64, (9, 35, 70), 157)
    sprite(logo, 228, 0, 0, 228, 104, 10, 62)
    return b''.join(
        b''.join(rgb[i:i+3]*4 for i in range(row, row+768, 3))*4 for row in range(0, len(rgb), 768))


def read_png(path):
    """Decode a bounded, non-interlaced RGB/RGBA 1024px user icon. Strip all private metadata."""
    if path.is_symlink() or not path.is_file() or path.stat().st_size > 16*1024*1024:
        raise ValueError('Expected a local 1024px PNG icon.')
    data = path.read_bytes()
    if not data.startswith(PNG):
        raise ValueError('Not a PNG icon.')
    pos, channels, chunks = len(PNG), 0, []
    while pos+12 <= len(data):
        length, kind = struct.unpack_from('>I4s', data, pos)
        part = data[pos+8:pos+8+length]
        if pos+length+12 > len(data) or zlib.crc32(kind+part) != int.from_bytes(data[pos+8+length:pos+12+length], 'big'):
            raise ValueError('Invalid PNG chunk.')
        if kind == b'IHDR':
            if length != 13 or part[:9] != struct.pack('>IIB', 1024, 1024, 8) or part[9] not in (2, 6) or any(part[10:]):
                raise ValueError('Use a 1024 x 1024, 8-bit RGB or RGBA, non-interlaced PNG icon.')
            channels = 3 if part[9] == 2 else 4
        elif kind == b'IDAT':
            chunks.append(part)
        elif kind == b'IEND':
            break
        pos += length+12
    stride = channels*1024
    size = (stride+1)*1024
    stream = zlib.decompressobj()
    raw = stream.decompress(b''.join(chunks), size+1)
    if not channels or not stream.eof or len(raw) != size:
        raise ValueError('Unexpected PNG size.')
    prior = bytearray(stride)
    rgb = bytearray()
    for start in range(0, len(raw), stride+1):
        mode, line = raw[start], bytearray(raw[start+1:start+1+stride])
        if mode > 4:
            raise ValueError('Invalid PNG filter.')
        if mode:
            for i, value in enumerate(line):
                left = line[i-channels] if i >= channels else 0
                up = prior[i]
                if mode == 4:
                    corner = prior[i-channels] if i >= channels else 0
                    a, b, c = abs(up-corner), abs(left-corner), abs(left+up-2*corner)
                    add = left if a <= b and a <= c else up if b <= c else corner
                else:
                    add = left if mode == 1 else up if mode == 2 else (left+up)//2
                line[i] = (value+add) & 255
        prior = line
        if channels == 4:
            line = line.copy()
            del line[3::4]
        rgb.extend(line)
    return bytes(rgb)


def encode(rgb, size):
    def chunk(kind, payload):
        return struct.pack('>I', len(payload)) + kind + payload + struct.pack('>I', zlib.crc32(kind+payload))
    stride = size*3
    rows = b''.join(b'\x00'+rgb[i:i+stride] for i in range(0, len(rgb), stride))
    return (PNG + chunk(b'IHDR', struct.pack('>IIBBBBB', size, size, 8, 2, 0, 0, 0))
            + chunk(b'sRGB', b'\0') + chunk(b'IDAT', zlib.compress(rows, 9)) + chunk(b'IEND', b''))


def scaled(rgb, size):
    # Integer area averaging, identical on little-endian Intel and Apple silicon.
    bounds = [(i*1024+size//2)//size for i in range(size+1)]
    spans = list(zip(bounds, bounds[1:]))
    out = bytearray()
    for top, bottom in spans:
        rows = [rgb[i*3072:(i+1)*3072] for i in range(top, bottom)]
        for left, right in spans:
            data = b''.join(row[left*3:right*3] for row in rows)
            n = (right-left)*(bottom-top)
            out.extend((sum(data[c::3])+n//2)//n for c in range(3))
    return encode(out, size)


def write_icons(rgb, destination):
    for size, name in SIZES.items():
        (destination/name).write_bytes(scaled(rgb, size))


if __name__ == '__main__':
    node, xnb, content, destination = map(Path, sys.argv[1:5])
    override = Path(__file__).resolve().parents[1]/'AppIcon.png'
    if not override.is_file():
        override = (Path.home()/'Library/Application Support/StarDuoBuilder/AppIcon.png' if sys.platform == 'darwin'
                    else Path(os.environ.get('APPDATA', Path.home()))/'StarDuoBuilder/AppIcon.png')
    rgb = read_png(override) if override.is_file() else title_icon(
        node, xnb, content, custom_content=sys.argv[5:] == ['--custom-content'])
    write_icons(rgb, destination)
