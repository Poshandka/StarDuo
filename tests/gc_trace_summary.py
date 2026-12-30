#!/usr/bin/env python3
"""Inspect IsolatedGcTrace v1. Output contains relative timing and counts only.

6..9 spans SGen stop through restart. 7..8 measures the fully stopped subset.
0/5 are collection notifications, not pause boundaries (concurrent collections
may span multiple pauses). Neither collection counts nor overlap imply a cause.
"""
import argparse
from bisect import bisect_right
from collections import Counter
import json
import math
import struct

HEADER, FRAME, EVENT = (struct.Struct('<%dq' % n) for n in (8, 14, 5))
MS = 1_000_000
MAX_EVENTS = 196608
MAX_BYTES = HEADER.size + FRAME.size * 18000 + EVENT.size * MAX_EVENTS
HEAT = {0: "nominal", 1: "fair", 2: "serious", 3: "critical"}


def ms(ns):
    return round(ns / MS, 6)


def stats(ns):
    data = sorted(ns)
    return {key: ms(data[math.ceil(p * len(data)) - 1]) if data else None
            for key, p in (("p50", .5), ("p95", .95), ("p99", .99), ("max", 1))}


def decode(data):
    if len(data) < HEADER.size:
        raise ValueError("missing trace header")
    v, start, end, fw, nf, ew, ne, truncated = HEADER.unpack_from(data)
    if ((v, fw, ew) != (1, 14, 5) or not 0 <= start < end or truncated not in (0, 1)
            or not 0 <= nf <= 18000 or not 0 <= ne <= MAX_EVENTS):
        raise ValueError("invalid or unsupported trace header")
    split = HEADER.size + nf * FRAME.size
    if len(data) != split + ne * EVENT.size:
        raise ValueError("trace length differs from header")
    return (start, end, bool(truncated), ne, list(FRAME.iter_unpack(data[HEADER.size:split])),
            EVENT.iter_unpack(data[split:]))


def kind(row):
    return "gen%d/%s" % (row[3], "serial" if row[4] else "nonserial")


def stop_kind(before, after):
    return before if before == after else before + "->" + after


def boundaries(events):
    # Never sort, repair, or pair across missing or reordered notifications.
    opened, pairs, issues = {}, {6: [], 7: []}, Counter()
    previous, latest, markers = None, -1, []
    for row in events:
        seq, t, event, generation, serial = row
        bad = (seq <= 0 or t < latest or (previous is not None and seq <= previous)
               or event not in (6, 10, 7, 0, 5, 8, 11, 9) or generation < 0 or serial not in (0, 1))
        gap = previous is not None and seq > previous + 1
        if gap or bad:
            issues["unpaired"] += len(opened)
            opened.clear()
            if gap:
                issues["missingEvents"] += seq - previous - 1
            if bad:
                issues["invalidOrReordered"] += 1
        previous = max(previous or 0, seq)
        latest = max(latest, t)
        if bad:
            continue
        if event in (6, 9) and 7 in opened:
            # A fully-stopped portion cannot cross a restart or a new stop.
            opened.pop(7)
            issues["unpaired"] += 1
        if event in (0, 5):
            markers.append(row)
        elif event in pairs:
            if event in opened:
                issues["unpaired"] += 1
            opened[event] = row
        elif event in (8, 9):
            begin = 7 if event == 8 else 6
            left = opened.pop(begin, None)
            if left is None:
                issues["unpaired"] += 1
            else:
                pairs[begin].append((left[1], t, kind(left), kind(row)))
    if opened:
        issues["unpaired"] += len(opened)
    return pairs, markers, issues


def intervals(frames, start, end):
    spans, anchor, last_at, last_draw = [], None, -1, -1
    repeats = invalid = 0
    for index, frame in enumerate(frames):
        at, draw = frame[:2]
        if (not start <= at <= end or at <= last_at or draw > at or
                (draw and (draw < start or draw < last_draw or (draw > last_draw and draw < last_at)))):
            invalid += 1
            anchor = None
            continue
        last_at = at
        if not draw:
            anchor = None
        elif draw == last_draw:
            repeats += 1
        else:
            if anchor is not None:
                spans.append((last_draw, draw, anchor, index))
            anchor, last_draw = index, draw
    return spans, repeats, invalid


def summarize(data, slow_ms=33.33, top=12):
    start, end, truncated, ne, frames, events = decode(data)
    pairs, markers, issues = boundaries(events)
    spans, repeats, invalid = intervals(frames, start, end)
    marker_times = [row[1] for row in markers]
    ends = {k: [p[1] for p in v] for k, v in pairs.items()}

    def collections(a, b):
        rows = markers[bisect_right(marker_times, a):bisect_right(marker_times, b)]
        # The 0/5 marker flag can be false even within a serial stop.
        # Use generation only here; report the stop flags on 7/8 separately.
        return {name: dict(Counter("gen%d" % r[3] for r in rows if r[2] == code))
                for name, code in (("begin", 0), ("end", 5))}

    def overlap(k, a, b):
        # Each family is disjoint. Clip both sides even if a pause covers
        # multiple Rendered intervals. Never add nested families together.
        i = bisect_right(ends[k], a)
        total, types = 0, Counter()
        while i < len(pairs[k]) and pairs[k][i][0] < b:
            left, right, before, after = pairs[k][i]
            n = min(right, b) - max(left, a)
            if n > 0:
                total += n
                types[stop_kind(before, after)] += n
            i += 1
        return total, {name: ms(n) for name, n in types.items()}

    def detail(span):
        a, b, first, last = span
        # Rendered fires within Draw. Update/Draw belong to callbacks ending
        # here, Dispatch/Present and observer cost trail the preceding draw.
        # Whole Draw duration is context, not an exact subinterval or GPU time.
        rows = frames[first + 1:last + 1]
        tails = frames[first:last]
        phases = {k: round(sum(r[i] for r in source) / 1000, 3) for k, i, source in
                  (("update", 5, rows), ("draw", 6, rows), ("present", 7, tails), ("dispatch", 8, tails))}
        outer, _ = overlap(6, a, b)
        inner, types = overlap(7, a, b)
        return dict(endMs=ms(b - start), gapMs=ms(b - a), stopRestartMs=ms(outer),
                    fullyStoppedMs=ms(inner), fullyStoppedByTypeMs=types, collections=collections(a, b),
                    callbacks=last-first, updates=sum(r[4] for r in rows),
                    callbackPhaseMs=phases, largestMeasuredPhase=max(phases, key=phases.get) if any(phases.values()) else None,
                    gcCountDelta=[frames[last][i] - frames[first][i] for i in (9, 10)],
                    memoryHold=any(r[11] for r in frames[first:last+1]),
                    thermal=HEAT.get(frames[last][12], "unknown"), observerMs=ms(sum(r[13] for r in tails)))

    gaps = [b-a for a, b, _, _ in spans]
    slow = sorted((s for s in spans if s[1]-s[0] > slow_ms * MS), key=lambda s: s[0]-s[1])
    total = sum(gaps)
    # MemoryHold is a 60-second policy latch. Entries do not count iOS warnings.
    result = dict(durationMs=ms(end-start), callbacks=len(frames), renderedIntervals=len(gaps),
                  renderedCoveragePct=round(100 * total / (end-start), 3),
                  renderedFps=round(len(gaps)*1000*MS/total, 3) if total else None,
                  duplicateDrawCallbacks=repeats, invalidCallbacks=invalid, truncated=truncated,
                  events=ne, eventIssues=dict(issues),
                  gcCoverage="partial" if truncated or issues else "recorded" if ne else "no-events",
                  collections=collections(start, end), gapMs=stats(gaps),
                  overMs={str(t): sum(n > t * MS for n in gaps) for t in (33, 50, 100)},
                  thermalSamples=dict(Counter(HEAT.get(r[12], "unknown") for r in frames)),
                  memoryHoldSamples=sum(bool(r[11]) for r in frames),
                  memoryHoldEntries=sum(not a[11] and bool(b[11]) for a, b in zip(frames, frames[1:])),
                  gcCountDelta=[frames[-1][i]-frames[0][i] for i in (9, 10)] if frames else None,
                  observerMs=stats(r[13] for r in frames), observerTotalMs=ms(sum(r[13] for r in frames)),
                  slowThresholdMs=slow_ms, slowCount=len(slow), slow=[detail(s) for s in slow[:top]])
    for k, name in ((6, "stopRestart"), (7, "fullyStopped")):
        durations = [min(y, end)-max(x, start) for x, y, *_ in pairs[k] if x < end and y > start]
        result[name] = dict(count=len(durations), totalMs=ms(sum(durations)), maxMs=ms(max(durations, default=0)),
                            renderedOverlapMs=ms(sum(overlap(k, a, b)[0] for a, b, *_ in spans)))
    # A concurrent build can still stop serially. Count each complete 7..8
    # pair once, even across draws or when --top excludes the enclosing gap.
    by_type = {}
    for x, y, before, after in pairs[7]:
        if x < end and y > start:
            duration = min(y, end) - max(x, start)
            by_type.setdefault(stop_kind(before, after), []).append(duration)
    result["fullyStoppedByType"] = {
        key: dict(count=len(v), maxMs=ms(max(v)), totalMs=ms(sum(v)),
                  over100Ms=sum(t > 100 * MS for t in v))
        for key, v in by_type.items()
    }
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("trace")
    parser.add_argument("--slow-ms", type=float, default=33.33)
    parser.add_argument("--top", type=int, default=12)
    args = parser.parse_args()
    if not math.isfinite(args.slow_ms) or args.slow_ms < 0 or args.top < 0:
        parser.error("threshold and number of rows must be finite and nonnegative")
    try:
        with open(args.trace, 'rb') as f:
            report = summarize(f.read(MAX_BYTES + 1), args.slow_ms, args.top)
    except OSError:
        parser.error("unable to read trace")
    except ValueError as error:
        parser.error(str(error))
    print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
