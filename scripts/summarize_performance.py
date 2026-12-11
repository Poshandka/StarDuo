"""Summarize eligible draw windows from a StarDuo performance JSONL file."""
import argparse
from collections import Counter
import json
import math
from pathlib import Path


def summarize(path):
    windows = excluded = coalesced = lost = overflows = draws = intervals = callbacks = 0
    elapsed_ms = io_ms = 0.0
    histogram, stops, caps = Counter(), Counter(), Counter()
    gc = [0, 0, 0]
    reads = 0
    first_heat = {}
    devices = Counter()
    uploads = Counter()
    upload_calls = Counter()
    header = None
    legacy = []
    tails = {}
    for line in path.read_text().splitlines():
        w = json.loads(line)
        if 'format' in w:
            header = w
            continue
        if 'eligibleForSummary' not in w:
            legacy.append({k:w.get(k) for k in ('elapsedSeconds','fps','p95Milliseconds','longIntervals','thermalCallbacks','timelineOverwritten')})
            continue
        coalesced = max(coalesced, w.get('coalescedWindows', 0))
        if not w['eligibleForSummary']:
            excluded += 1
            continue
        windows += 1
        lost += w['timelineOverwritten']
        overflows += w['intervalOverflow']
        draws += w['frames']
        callbacks += w['callbacks']
        intervals += w['intervals']
        elapsed_ms += w['intervalTotalMs']
        for name, count in w['longIntervals'].items():
            stops[name] += count
        histogram.update({int(k): v for k, v in w['intervalHistogram'].items()})
        devices.update(w.get('deviceInput', {}))
        gc = [a+b for a,b in zip(gc,w['gcCollections'])]
        reads += w['syncReadback']['count']
        io_ms += w['syncReadback']['milliseconds']
        caps.update({k:w[k] for k in ('userCapCallbacks','menuCapCallbacks')})
        for row in w['textureUploads']['assemblies']:
            uploads[row['assembly']] += row['bytes']
            upload_calls[row['assembly']] += row['calls']
        for event in w['afterTenDraws']:
            entry = tails.setdefault(event['interaction'], dict(completed=0,maxIntervalMs=0,missedVsync=0))
            entry['completed'] += event['completed']
            entry['maxIntervalMs'] = max(entry['maxIntervalMs'],event['maxIntervalMs'])
            entry['missedVsync'] += event['missedVsync']
        for name in ('Fair','Serious'):
            first = w.get('first'+name+'Seconds')
            if first is not None:
                first_heat.setdefault(name, first)
    if legacy:
        return dict(measurementRevision=header and header.get('measurementRevision'), foregroundSamplingAvailable=False,
                    originalWindows=legacy, eligibleSummary=None)
    cutoff = math.ceil(sum(histogram.values()) * .95)
    cumulative = 0
    p95 = None
    for bucket in sorted(histogram):
        cumulative += histogram[bucket]
        if cumulative >= cutoff:
            p95 = bucket / 10
            break
    return dict(profile=header and header.get('aotProfile'), eligibleWindows=windows,
                excludedInactiveWindows=excluded, coalescedWindows=coalesced, timelineEventsLost=lost,
                intervalOverflow=overflows, drawnFrames=draws, callbacks=callbacks,
                deliveredFPS=1000*intervals/elapsed_ms if elapsed_ms else None,
                p95UpperMs=p95, longFrames=dict(stops), gc=gc, syncReadbacks=reads,
                syncMilliseconds=io_ms, capCallbacks=dict(caps), deviceInput=dict(devices) or None,
                firstSampledThermalSeconds=first_heat, afterTenDraws=tails,
                uploadTop5=[dict(assembly=k,bytes=b,calls=upload_calls[k]) for k,b in uploads.most_common(5)])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('recordings', type=Path, nargs='+')
    for path in parser.parse_args().recordings:
        print(json.dumps(summarize(path), indent=2, ensure_ascii=False))
