"""Create legacy iOS app icon PNGs from the player's own Windows Steam executable."""
import ctypes
from ctypes import wintypes as win
from pathlib import Path
import struct
import sys
import zlib


def write_icon(executable, size, output):
    gdi, user = ctypes.windll.gdi32, ctypes.windll.user32
    extract = user.PrivateExtractIconsW
    extract.argtypes = [win.LPCWSTR, ctypes.c_int, ctypes.c_int, ctypes.c_int,
                        ctypes.POINTER(win.HICON), ctypes.POINTER(win.UINT), win.UINT, win.UINT]
    gdi.CreateCompatibleDC.argtypes = [win.HDC]
    gdi.CreateCompatibleDC.restype = win.HDC
    gdi.CreateDIBSection.argtypes = [win.HDC, ctypes.c_void_p, win.UINT, ctypes.POINTER(ctypes.c_void_p), win.HANDLE, win.DWORD]
    gdi.CreateDIBSection.restype = win.HBITMAP
    gdi.SelectObject.argtypes = [win.HDC, win.HANDLE]
    gdi.SelectObject.restype = win.HANDLE
    gdi.DeleteObject.argtypes = [win.HANDLE]
    gdi.DeleteDC.argtypes = [win.HDC]
    user.DestroyIcon.argtypes = [win.HICON]
    user.DrawIconEx.argtypes = [win.HDC, ctypes.c_int, ctypes.c_int, win.HICON, ctypes.c_int, ctypes.c_int,
                                win.UINT, win.HBRUSH, win.UINT]
    icon = win.HICON()
    if extract(str(executable), 0, size, size, ctypes.byref(icon), None, 1, 0) != 1 or not icon:
        raise ValueError("Steam game icon missing from " + executable.name)
    dc = gdi.CreateCompatibleDC(None)
    pixels = ctypes.c_void_p()
    header = struct.pack('<IiiHHIIiiII', 40, size, -size, 1, 32, 0, 0, 0, 0, 0, 0)
    bitmap = gdi.CreateDIBSection(dc, header, 0, ctypes.byref(pixels), None, 0)
    previous = gdi.SelectObject(dc, bitmap) if bitmap else None
    try:
        if not previous or not pixels or not user.DrawIconEx(dc, 0, 0, icon, size, size, 0, None, 3):
            raise OSError('Could not rasterize the Steam game icon')
        gdi.GdiFlush()
        rgba = ctypes.string_at(pixels, size * size * 4)
        rgb = bytearray(size * size * 3)
        for dst, src in enumerate((2, 1, 0)):
            rgb[dst::3] = rgba[src::4]
        stride = size * 3
        rows = b''.join(b'\x00' + rgb[i:i+stride] for i in range(0, len(rgb), stride))
        def chunk(kind, payload):
            return struct.pack('>I', len(payload)) + kind + payload + struct.pack('>I', zlib.crc32(kind+payload))
        output.write_bytes(b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', size, size, 8, 2, 0, 0, 0))
                           + chunk(b'IDAT', zlib.compress(rows, 9)) + chunk(b'IEND', b''))
    finally:
        if previous: gdi.SelectObject(dc, previous)
        if bitmap: gdi.DeleteObject(bitmap)
        if dc: gdi.DeleteDC(dc)
        user.DestroyIcon(icon)


if __name__ == '__main__':
    source, destination = map(Path, sys.argv[1:])
    for pixels, name in [(120, 'AppIcon60x60@2x.png'), (180, 'AppIcon60x60@3x.png'),
                         (152, 'AppIcon76x76@2x~ipad.png'), (167, 'AppIcon83.5x83.5@2x~ipad.png')]:
        write_icon(source, pixels, destination/name)
