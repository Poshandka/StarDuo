"""Synthetic data only. Run with python3 -B tests/test_gc_trace_summary.py."""
import importlib.util
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location("trace", Path(__file__).with_name("gc_trace_summary.py"))
trace = importlib.util.module_from_spec(spec)
spec.loader.exec_module(trace)
MS = trace.MS


def frame(draw, at=None, update=1000, present=200, hold=0, thermal=0, gc=0):
    return trace.FRAME.pack((draw + 1 if at is None else at)*MS, draw*MS, 0, 0, 1, update,
                            500, present, 40, gc, gc, hold, thermal, 1200)


def fixture(rows, events=(), truncated=0):
    return (trace.HEADER.pack(1, 0, 200*MS, 14, len(rows), 5, len(events), truncated)
            + b"".join(rows) + b"".join(trace.EVENT.pack(seq, t*MS, event, generation, serial)
                                        for seq, t, event, generation, serial in events))


class TraceTests(unittest.TestCase):
    def test_clipped_overlaps_no_double_count(self):
        rows = [frame(10, present=3000), frame(10, at=15), frame(116, update=80000, thermal=2, hold=1, gc=1),
                frame(166, hold=1, thermal=1)]
        events = [(13, 5, 6, 0, 0), (14, 6, 10, 0, 0), (15, 12, 7, 0, 0), (16, 14, 0, 0, 0),
                  (17, 15, 5, 0, 0), (18, 17, 0, 1, 1), (19, 120, 5, 1, 1), (20, 125, 8, 1, 1),
                  (21, 130, 11, 1, 1), (22, 170, 9, 1, 1)]
        result = trace.summarize(fixture(rows, events))
        self.assertEqual(result["renderedIntervals"], 2)
        self.assertEqual(result["duplicateDrawCallbacks"], 1)
        self.assertEqual(result["renderedCoveragePct"], 78)
        self.assertEqual(result["gcCoverage"], "recorded")
        self.assertEqual(result["overMs"], {"33": 2, "50": 1, "100": 1})
        self.assertEqual(result["gapMs"]["p99"], 106)
        self.assertEqual(result["stopRestart"]["totalMs"], 165)
        self.assertEqual(result["stopRestart"]["renderedOverlapMs"], 156)
        self.assertEqual(result["fullyStopped"]["renderedOverlapMs"], 113)
        first, second = result["slow"]
        self.assertEqual([first["stopRestartMs"], second["stopRestartMs"]], [106, 50])
        self.assertEqual([first["fullyStoppedMs"], second["fullyStoppedMs"]], [104, 9])
        self.assertEqual(first["fullyStoppedByTypeMs"], {"gen0/nonserial->gen1/serial": 104})
        self.assertEqual(first["collections"]["begin"], {"gen0": 1, "gen1": 1})
        self.assertEqual(second["collections"]["end"], {"gen1": 1})
        self.assertEqual(first["largestMeasuredPhase"], "update")
        self.assertEqual(first["callbackPhaseMs"]["present"], 3.2)
        self.assertEqual(first["updates"], 2)
        self.assertEqual(first["gcCountDelta"], [1, 1])
        self.assertEqual(first["observerMs"], 0.0024)
        self.assertEqual(first["thermal"], "serious")
        self.assertEqual(result["memoryHoldEntries"], 1)
        self.assertEqual(result["memoryHoldSamples"], 2)

    def test_missing_sequence_and_backwards_events(self):
        for seq, time in [(4, 35), (3, 17), (1, 35)]:
            events = [(1, 16, 6, 1, 0), (2, 18, 7, 1, 0), (seq, time, 8, 1, 0), (seq+1, 36, 9, 1, 0),
                      (6, 45, 6, 0, 0), (7, 46, 7, 0, 0), (8, 50, 8, 0, 0), (9, 55, 9, 0, 0)]
            result = trace.summarize(fixture([frame(10), frame(116)], events))
            self.assertEqual(result["gcCoverage"], "partial")
            self.assertEqual(result["fullyStopped"]["totalMs"], 4)
            self.assertEqual(result["stopRestart"]["totalMs"], 10)

    def test_render_clock_reset(self):
        rows = [frame(10), frame(80), frame(25, at=90), frame(140), frame(190)]
        result = trace.summarize(fixture(rows), top=1)
        self.assertEqual(result["invalidCallbacks"], 1)
        self.assertEqual(result["renderedIntervals"], 2)
        self.assertEqual(result["gcCoverage"], "no-events")
        self.assertEqual(result["slowCount"], 2)
        self.assertEqual(len(result["slow"]), 1)

    def test_collections_are_not_pauses(self):
        events = [(19, 10, 0, 1, 0), (20, 117, 5, 1, 0)]
        result = trace.summarize(fixture([frame(5), frame(130, gc=1)], events))
        self.assertEqual(result["slow"][0]["fullyStoppedMs"], 0)
        self.assertEqual(result["slow"][0]["stopRestartMs"], 0)
        self.assertEqual(result["collections"]["begin"], {"gen1": 1})
        self.assertEqual(result["fullyStoppedByType"], {})

    def test_serial_and_nonserial_stops_independent_of_top_and_draws(self):
        events = [(1, 3, 7, 0, 0), (2, 5, 8, 0, 0),
                  (3, 6, 7, 1, 1), (4, 156, 8, 1, 1),
                  (5, 160, 7, 0, 0), (6, 161, 8, 0, 0),
                  (7, 199, 7, 0, 0), (8, 202, 8, 1, 1)]
        result = trace.summarize(fixture([frame(5), frame(160), frame(193)], events), top=0)
        self.assertEqual(result["slow"], [])
        self.assertEqual(result["fullyStoppedByType"], {
            "gen0/nonserial": dict(count=2, maxMs=2, totalMs=3, over100Ms=0),
            "gen1/serial": dict(count=1, maxMs=150, totalMs=150, over100Ms=1),
            "gen0/nonserial->gen1/serial": dict(count=1, maxMs=1, totalMs=1, over100Ms=0),
        })

    def test_bounds_and_truncation(self):
        data = fixture([], truncated=1)
        self.assertEqual(trace.summarize(data)["gcCoverage"], "partial")
        self.assertIsNone(trace.summarize(data)["renderedFps"])
        for bad in (b"", data[:-1], data + b"extra", b"\x02" + data[1:]):
            with self.assertRaises(ValueError):
                trace.summarize(bad)


if __name__ == '__main__':
    unittest.main()
