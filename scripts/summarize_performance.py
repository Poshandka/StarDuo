"""Summarize eligible draw windows from a StarDuo performance JSONL file."""
import argparse
from collections import Counter, deque
import json
import math
from pathlib import Path


def quantile(histogram, fraction, unit):
    rank = math.ceil(sum(histogram.values()) * fraction)
    if not rank:
        return None
    for bucket in sorted(histogram):
        rank -= histogram[bucket]
        if rank <= 0:
            return bucket / unit


class Delivery:
    """Merge raw counts and histogram buckets. Never average per-window quantiles."""
    def __init__(self):
        self.ms = self.n = 0
        self.bins = Counter()
        self.stops = Counter()
        self.raw_max = self.rounded_max = None
        self.missing_raw = False

    def add(self, row):
        self.ms += row['intervalTotalMs']
        self.n += row['intervals']
        self.bins.update({int(k):v for k,v in row['intervalHistogram'].items()})
        self.stops.update(row['longIntervals'])
        if row['intervals']:
            if row.get('rawMaxMs') is None:
                self.missing_raw = True
            else:
                self.raw_max = max(self.raw_max or 0, row['rawMaxMs'])
            if row.get('maxIntervalMilliseconds') is not None:
                self.rounded_max = max(self.rounded_max or 0, row['maxIntervalMilliseconds'])

    def result(self):
        recorded = sum(self.bins.values())
        return dict(intervals=self.n, seconds=self.ms/1000, histogramSamples=recorded,
                    histogramCoverage=recorded/self.n if self.n else None,
                    deliveredFPS=1000*self.n/self.ms if self.ms else None,
                    p50UpperMs=quantile(self.bins,.50,10), p95UpperMs=quantile(self.bins,.95,10),
                    p99UpperMs=quantile(self.bins,.99,10), p999UpperMs=quantile(self.bins,.999,10),
                    rawMaxMs=None if self.missing_raw else self.raw_max, roundedMaxMs=self.rounded_max,
                    longFrames=dict(self.stops), perMinute={k:60000*v/self.ms if self.ms else None
                                                          for k,v in self.stops.items()})


# In v11 the pacing reason changes only on a rate shift. A Fair ceiling
# can remain active at 40 Hz even when the last shift was a recovery from 30.
# Only these final controller decisions establish a ceiling. An observation,
# a temperature sample or a low Hz count by itself does not.
THERMAL_FALLBACKS = frozenset({
    'thermal-serious', 'thermal-critical', 'fair-window-expired',
    'fair-world-target-changed', 'fair-world-step-not-applied',
    'fair-prior-world-step-timeout', 'fair-world-not-available',
    'fair-no-effective-quality-step', 'fair-controller-unavailable',
    'fair-step-no-longer-effective', 'fair-radiance-step-unavailable',
})


class AudioActivity:
    """Observed cue completions only. No inference about audibility or cause."""
    def __init__(self):
        self.peak = self.same = self.gaps = self.busy = self.stalls = self.restarts = 0
        self.submits = self.slow_submits = self.submit_gaps = 0
        self.max_submit_us = None
        self.reset()

    def reset(self):
        self.recent = deque()
        self.counts = Counter()
        self.last_four = deque(maxlen=4)
        self.lock = self.restart = self.slow_submit = None

    def observe(self, e):
        at = e.get("us")
        if at is None:
            return
        kind = e["kind"]
        if kind == "CueStart":
            cue = e["a"]
            while self.recent and self.recent[0][0] <= at - 50000:
                _, old = self.recent.popleft()
                self.counts[old] -= 1
                if not self.counts[old]:
                    del self.counts[old]
            self.recent.append((at, cue))
            self.last_four.append(at)
            self.counts[cue] += 1
            self.peak = max(self.peak, len(self.recent))
            self.same = max(self.same, self.counts[cue])
        elif kind == "CueLock" and e["c"] >= 1000:
            self.lock = at
        elif kind == "CueSubmit":
            # Time inside the existing Play call. Keep it distinct from
            # waiting for UpdateLock and from the enclosing CueStart.
            self.submits += 1
            self.max_submit_us = max(self.max_submit_us or 0, e["c"])
            if e["c"] >= 20000:
                self.slow_submit = at
                self.slow_submits += 1
        elif kind == "AudioRestart":
            self.restart = at
        elif kind == "FrameGap" and e["a"] > 50000:
            start = at - e["a"]
            self.gaps += 1
            if len(self.last_four) == 4 and self.last_four[0] > start:
                self.busy += 1
            if self.lock is not None and self.lock > start:
                self.stalls += 1
            if self.slow_submit is not None and start < self.slow_submit <= at:
                self.submit_gaps += 1
            if self.restart is not None and self.restart > start:
                self.restarts += 1

    def result(self):
        return dict(peakCueStartsIn50ms=self.peak, peakSameCueIn50ms=self.same,
                    observedGapsOver50ms=self.gaps, gapsWithFourCueStarts=self.busy,
                    gapsWithLockAtLeast1ms=self.stalls, gapsWithRestart=self.restarts,
                    cueSubmits=self.submits, submitsAtLeast20ms=self.slow_submits,
                    maxSubmitMs=None if self.max_submit_us is None else self.max_submit_us / 1000,
                    gapsWithSubmitAtLeast20ms=self.submit_gaps)


def summarize(path):
    windows = excluded = coalesced = lost = overflows = draws = intervals = callbacks = 0
    io_ms = 0.0
    caps = Counter()
    route, complete, protected = Delivery(), Delivery(), Delivery()
    groups = {}
    classified = update_total = missing_steps = surplus_steps = 0
    inferred = unresolved = ceiling_callbacks = 0
    updates, catchup, event_counts = Counter(), Counter(), Counter()
    activity = AudioActivity()
    min_queue_us = max_refill_us = max_cue_us = max_lock_us = None
    sampled_seconds = 0.0
    all_lost = 0
    gc = [0, 0, 0]
    reads = 0
    first_heat = {}
    devices = Counter()
    uploads = Counter()
    upload_calls = Counter()
    header = None
    legacy = []
    tails = {}
    with path.open(encoding='utf-8-sig') as stream:
        for line in stream:
            w = json.loads(line)
            if 'format' in w:
                header = w
                continue
            if 'eligibleForSummary' not in w:
                legacy.append({k:w.get(k) for k in ('elapsedSeconds','fps','p95Milliseconds','longIntervals','thermalCallbacks','timelineOverwritten')})
                continue
            coalesced = max(coalesced, w.get('coalescedWindows', 0))
            complete.add(w)
            all_lost += w['timelineOverwritten']
            sampled_seconds = max(sampled_seconds,w.get('elapsedSeconds',0))
            if not w['eligibleForSummary'] or w['timelineOverwritten']:
                activity.reset()
            if not w['eligibleForSummary']:
                excluded += 1
                continue
            windows += 1
            lost += w['timelineOverwritten']
            overflows += w['intervalOverflow']
            draws += w['frames']
            callbacks += w['callbacks']
            intervals += w['intervals']
            route.add(w)
            decisions = w.get('thermalDecisionCallbacks', {})
            limited = sum(n for reason, n in decisions.items() if reason in THERMAL_FALLBACKS)
            ceiling_callbacks += limited
            # Never assign part of a mixed window using its ending state.
            all_limited = limited > 0 and limited == w['callbacks'] == sum(decisions.values())
            for group in w.get('intervalGroups',[]):
                classified += group['intervals']
                phase = group['phase']
                if group['thermalProtection'] or all_limited:
                    if not group['thermalProtection']:
                        inferred += group['intervals']
                    protected.add(group)
                    phase += '/thermal'
                elif limited:
                    # Records with a partial ceiling and no per-interval flag are
                    # insufficient to label these draws as normal play.
                    unresolved += group['intervals']
                    phase += '/mixed-thermal'
                if phase not in groups:
                    groups[phase] = Delivery()
                groups[phase].add(group)
            # A manual flush can drain steps of the next (still open) callback.
            # Keep the samples for timing, but never let them replace a lost
            # step in another window or produce coverage greater than one.
            reported = w.get('updates')
            sampled = 0
            for e in w.get('timeline',[]):
                kind = e['kind']
                event_counts[kind] += 1
                if kind in ('CueStart', 'CueLock', 'CueSubmit', 'AudioRestart', 'FrameGap'):
                    activity.observe(e)
                if kind == 'Update':
                    sampled += 1
                    updates[e['c']] += 1
                    catchup[e['a']] += 1
                elif kind == 'StreamQueue':
                    min_queue_us = min(min_queue_us,e['b']) if min_queue_us is not None else e['b']
                elif kind == 'AudioRefill':
                    max_refill_us = max(max_refill_us or 0,e['b'])
                elif kind == 'CueStart':
                    max_cue_us = max(max_cue_us or 0,e['c'])
                elif kind == 'CueLock':
                    max_lock_us = max(max_lock_us or 0,e['c'])
            if reported is not None:
                update_total += reported
                missing_steps += max(0, reported - sampled)
                surplus_steps += max(0, sampled - reported)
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
    counts = route.result()
    step_count = sum(updates.values())
    def ms(us):
        return us/1000 if us is not None else None
    return dict(profile=header and header.get('aotProfile'), eligibleWindows=windows,
                excludedInactiveWindows=excluded, coalescedWindows=coalesced, timelineEventsLost=lost,
                intervalOverflow=overflows, drawnFrames=draws, callbacks=callbacks,
                **counts, allRecordedWindows=complete.result(), allTimelineEventsLost=all_lost,
                phaseGroups={k:v.result() for k,v in groups.items()},
                protectedIntervals=protected.result() if classified else None,
                thermalCoverage=dict(ceilingDecisionCallbacks=ceiling_callbacks,
                                     inferredIntervals=inferred, ambiguousIntervals=unresolved),
                sampling=dict(foregroundWindowFraction=windows/(windows+excluded) if windows+excluded else None,
                              intervalPhaseFraction=classified/intervals if intervals else None,
                              lastWindowEndSeconds=sampled_seconds or None,
                              completedCallbackSteps=update_total,
                              missingStepSamples=missing_steps, surplusStepSamples=surplus_steps,
                              observedStepFraction=(update_total-missing_steps)/update_total if update_total else None),
                update=dict(stepSamples=step_count, p50Ms=quantile(updates,.50,1000),
                            p95Ms=quantile(updates,.95,1000), p99Ms=quantile(updates,.99,1000),
                            maxMs=ms(max(updates,default=None)), extraStepSamples=sum(v for k,v in catchup.items() if k>1),
                            maxStepsInCallback=max(catchup,default=None)),
                audio=dict(activity=activity.result(), cues=event_counts['CueStart'], maxStartMs=ms(max_cue_us),
                           maxLockMs=ms(max_lock_us), refills=event_counts['AudioRefill'],
                           maxRefillGapMs=ms(max_refill_us), minQueueMs=ms(min_queue_us),
                           restarts=event_counts['AudioRestart'], queueSamples=event_counts['StreamQueue']),
                gpuMs=None, gc=gc, syncReadbacks=reads,
                syncMilliseconds=io_ms, capCallbacks=dict(caps), deviceInput=dict(devices) or None,
                firstSampledThermalSeconds=first_heat, afterTenDraws=tails,
                uploadTop5=[dict(assembly=k,bytes=b,calls=upload_calls[k]) for k,b in uploads.most_common(5)])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('recordings', type=Path, nargs='+')
    for path in parser.parse_args().recordings:
        print(json.dumps(summarize(path), indent=2, ensure_ascii=False))
