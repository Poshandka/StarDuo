"""Write only the four Finder preferences and three positions for this HFS+ DMG.

Finder-created .DS_Store files can include the build machine's volume UUID,
private workspace paths, nested image bookmarks, deleted records and tab state.
Generate the small single-page view directly, without changing Finder preferences.
"""
import plistlib
import struct
from datetime import datetime


def _ints(*numbers):
    return struct.pack('>' + 'I' * len(numbers), *numbers)


def _background_alias(volume):
    """Alias v2, confined to the mounted image. No alias to the outer DMG."""
    folder = volume / '.background'
    picture = folder / 'Farm.tiff'
    if (picture.is_symlink() or folder.is_symlink() or not picture.is_file()
            or picture.stat().st_dev != volume.stat().st_dev):
        raise ValueError('Expected the background on the image itself.')

    def times(path):
        stamp = int(path.stat().st_birthtime)
        seconds = stamp + 2082844800  # Seconds since 1904-01-01.
        return seconds + int(datetime.fromtimestamp(stamp).astimezone().utcoffset().total_seconds()), seconds << 16

    def tag(key, data):
        return struct.pack('>hH', key, len(data)) + data + b'\0' * (len(data) % 2)

    def name(value):
        encoded = value.encode('utf-16be')
        return struct.pack('>H', len(encoded) // 2) + encoded

    vol_date, vol_utc = times(volume)
    pic_date, pic_utc = times(picture)
    parent_id = folder.stat().st_ino
    # Unicode names and the volume-relative POSIX path carry the true names.
    legacy = volume.name.encode('mac_roman', errors='replace')
    base = struct.pack('>4sHHH28pI2sHI64pII8xhhI12x', b'', 0, 2, 0, legacy,
                       vol_date, b'H+', 5, parent_id, picture.name.encode('ascii'),
                       picture.stat().st_ino, pic_date, -1, -1, 0x0d02)
    payload = b''.join([
        base, tag(0, folder.name.encode()), tag(16, struct.pack('>Q', vol_utc)),
        tag(17, struct.pack('>Q', pic_utc)), tag(1, _ints(parent_id)),
        tag(14, name(picture.name)), tag(15, name(volume.name)),
        tag(18, b'/.background/Farm.tiff'), tag(19, ('/Volumes/' + volume.name).encode()),
        tag(-1, b'')])
    return payload[:4] + struct.pack('>H', len(payload)) + payload[6:]


def finder_view(volume):
    """Return a new Finder icon view. Coordinates are in points, including on Retina."""
    window = dict(ShowStatusBar=False, ShowToolbar=False, ShowTabView=False,
                  ShowSidebar=False, ContainerShowSidebar=False, ShowPathbar=False,
                  WindowBounds='{{140, 125}, {720, 668}}')
    icons = dict(backgroundType=2, backgroundImageAlias=_background_alias(volume),
                 backgroundColorRed=1., backgroundColorGreen=1., backgroundColorBlue=1.,
                 gridOffsetX=0., gridOffsetY=0., gridSpacing=100., arrangeBy='none',
                 iconSize=96., textSize=13., showIconPreview=False,
                 labelOnBottom=True, showItemInfo=False, viewOptionsVersion=1)

    def record(filename, key, data):
        name = filename.encode('utf-16be')
        return _ints(len(name) // 2) + name + key + data

    def blob(data):
        return b'blob' + _ints(len(data)) + data

    def options(key, values):
        return record('.', key, blob(plistlib.dumps(values, fmt=plistlib.FMT_BINARY)))

    records = [options(b'bwsp', window), options(b'icvp', icons),
               record('.', b'vSrn', b'long' + _ints(1)), record('.', b'vstl', b'typeicnv')]
    for item, x, y in [('Applications', 540, 279), ('StarDuo Builder.app', 180, 279),
                       ('首次打开指引.pdf', 145, 440)]:
        records.append(record(item, b'Iloc', blob(_ints(x, y, 0xffffffff, 0xffff0000))))

    # Bud1 block addresses are relative to byte 4. Reserve a 32-byte header,
    # 32-byte tree index at 64, a 4 KiB leaf at 4096 and a 2 KiB map at 8192.
    leaf = _ints(0, len(records)) + b''.join(records)
    if len(leaf) > 4096:
        raise ValueError('Finder view exceeds one page.')
    directory = _ints(3, 0, 8192 | 11, 64 | 5, 4096 | 12).ljust(1032, b'\0')
    directory += _ints(1) + b'\x04DSDB' + _ints(1)
    free = {5: [32, 96], 11: [2048, 10240], 12: [12288]}
    for power in [7, 8, 9, 10, *range(14, 31)]:
        free[power] = [1 << power]
    for power in range(32):
        blocks = free.get(power, [])
        directory += _ints(len(blocks), *blocks)
    header = b'Bud1' + _ints(8192, 2048, 8192, 4096 | 12, 0, 0, 0)
    index = _ints(2, 0, len(records), 1, 4096)
    return (_ints(1) + header.ljust(64, b'\0') + index.ljust(4096 - 64, b'\0')
            + leaf.ljust(4096, b'\0') + directory.ljust(2048, b'\0'))
