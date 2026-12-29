"""Check paired 75% and 165% outdoor replays before comparing their timings."""
import argparse
import datetime as dt
import json
from pathlib import Path


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def replay(folder):
    status = json.loads((folder / 'status.json').read_bytes())['modDiagnostics']
    require(status['Healthy'] and not any(mod['LastError'] for mod in status['Mods']), 'Mod load failure')
    mods = sorted((mod['UniqueID'], mod['Version'], mod['State']) for mod in status['Mods'])
    markers = {}
    sizes = set()
    for line in (folder / 'route.txt').read_text(encoding='utf-8').splitlines():
        stamp, action, *fields = line.split()
        event = dict(f.split('=', 1) for f in fields if '=' in f)
        phase = event.get('phase')
        if phase not in ('2', '3'):
            continue
        size = tuple(map(int, event['size'].split(',')))
        require(len(size) == 2 and size[0] > size[1] > 0, 'expected landscape recording')
        sizes.add(size)
        if action in ('begin', 'end'):
            key = (phase, action)
            require(key not in markers, 'repeated phase')
            markers[key] = (dt.datetime.fromisoformat(stamp).timestamp(), event['loc'], event['tile'])

    require(len(markers) == 4 and len(sizes) == 1, 'missing route markers or changing field of view')
    logical, = sizes
    path = []
    for phase, scene in (('2', 'Farm'), ('3', 'Forest')):
        for action in ('begin', 'end'):
            stamp, location, tile = markers[phase, action]
            require(scene == location and (not path or stamp > path[-1][0]), 'route mismatch')
            path.append((stamp, tile))

    with (folder / 'perf').open(encoding='utf-8') as file:
        header = json.loads(next(file))
        runtime = tuple(header[k] for k in ('measurementRevision', 'runtimeStrategy', 'aotProfile'))
        targets = set()
        samples = []
        for line in file:
            w = json.loads(line)
            end = dt.datetime.fromisoformat(w['timestampUtc']).timestamp()
            start = end - w['intervalTotalMs'] / 1000
            if not path[0][0] <= start < end <= path[-1][0]:
                continue
            require(w['eligibleForSummary'] and not any(w[k] for k in
                    ('intervalOverflow', 'timelineOverwritten', 'coalescedWindows')), 'incomplete recording')
            t = w['targets']
            require(tuple(t['worldLogical']) == logical and t['worldPolicy'] == '1080', 'unexpected camera or budget')
            targets.add((tuple(t['worldPixels']), tuple(t['hudPixels'])))
            if start >= path[2][0] + .15 and w['intervalTotalMs'] >= 9900 and w['endingLocation'] == 'Forest' and (
                    set(w['scenePhaseCallbacks']) == {'outdoor-world'}):
                samples.append((w['frames'], w['intervalTotalMs']))
    require(len(targets) == 1 and len(samples) >= 2, 'changing targets or insufficient forest coverage')
    world, hud = targets.pop()
    key = runtime, tuple(tile for _, tile in path), hud, mods
    return key, logical, world, samples


def check(wide, close):
    rows = [replay(p) for p in (*wide, *close)]
    require(all(row[0] == rows[0][0] for row in rows), 'different runtime, route positions, HUD or Mods')
    for i in (0, 2):
        require(rows[i][1:3] == rows[i + 1][1:3], 'mismatched logical or rendered size')
    # The same viewport at these two zoom levels differs only by rounding.
    require(all(abs(w * 75 - c * 165) <= 240 for w, c in zip(rows[0][1], rows[2][1])),
            'expected distinct 75% and 165% coverage')
    count = min(len(row[-1]) for row in rows)
    for label, (_, logical, world, windows) in zip(('75 before', '75 after', '165 before', '165 after'), rows):
        frames, times = zip(*windows[:count])
        print(label, logical, world, count, 'windows', round(sum(frames) * 1000 / sum(times), 2), 'FPS')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for option in ('--wide', '--close'):
        parser.add_argument(option, required=True, nargs=2, type=Path, metavar=('BEFORE', 'AFTER'))
    args = parser.parse_args()
    try:
        check(args.wide, args.close)
    except (ValueError, OSError, KeyError, StopIteration) as exc:
        parser.error(str(exc))
