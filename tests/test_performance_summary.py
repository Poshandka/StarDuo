import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
import math

module = importlib.util.spec_from_file_location('summary', Path(__file__).resolve().parents[1] / 'scripts/summarize_performance.py')
summary = importlib.util.module_from_spec(module)
module.loader.exec_module(summary)


class SummaryTest(unittest.TestCase):
    def run_summary(self, rows):
        with tempfile.TemporaryDirectory() as root:
            path = Path(root) / 'private.jsonl'
            path.write_text('\n'.join(json.dumps(row) for row in rows))
            return summary.summarize(path)

    def test_uninstrumented_baseline(self):
        result = self.run_summary([dict(format=2,measurementRevision=8),dict(elapsedSeconds=10,fps=53.2)])
        self.assertIsNone(result['eligibleSummary'])
        self.assertEqual(result['originalWindows'][0]['fps'],53.2)

    def test_crossing_and_missing_samples(self):
        def group(phase,hot,n,ms):
            return dict(phase=phase,thermalProtection=hot,intervals=n,intervalTotalMs=ms*n,
                        rawMaxMs=ms,intervalHistogram={str(math.ceil(ms*10)):n},
                        longIntervals=dict(over33_33=n if ms>1000/30 else 0,
                                           over50=n if ms>50 else 0,over100=n if ms>100 else 0))
        def window(groups):
            return dict(eligibleForSummary=True, frames=1000,callbacks=1012,intervals=1000,
                        intervalTotalMs=sum(g['intervalTotalMs'] for g in groups),
                        intervalHistogram={k:v for g in groups for k,v in g['intervalHistogram'].items()},
                        longIntervals=dict(over33_33=2,over50=2,over100=1), intervalGroups=groups,
                        rawMaxMs=230.012, maxIntervalMilliseconds=230.01,timelineOverwritten=5,
                        intervalOverflow=0,textureUploads=dict(assemblies=[]),gcCollections=[0,0,0],
                        deviceInput={},syncReadback=dict(count=0,milliseconds=0),afterTenDraws=[],
                        menuCapCallbacks=0,userCapCallbacks=0,elapsedSeconds=21,updates=4,
                        timeline=[dict(kind="Update",a=1,c=3000),dict(kind="Update",a=2,c=3001),
                                  dict(kind="StreamQueue",b=0),dict(kind="AudioRestart")],
                        endingLocation="UndergroundMine346")
        old=window([group("control",False,989,16.61),group("menu",False,9,33.32),
                    group("control",True,1,67.91),group("transition",False,1,230.012)])
        r=self.run_summary([old])
        self.assertEqual((r["p99UpperMs"],r["p999UpperMs"],r["rawMaxMs"]),(33.4,68,230.012))
        self.assertEqual(r["phaseGroups"]["control"]["intervals"],989)
        self.assertEqual(r["phaseGroups"]["transition"]["longFrames"]["over100"],1)
        self.assertEqual(r["protectedIntervals"]["intervals"],1)
        self.assertAlmostEqual(r["perMinute"]["over50"],120/r["seconds"])
        self.assertEqual((r["sampling"]["observedStepFraction"],r["timelineEventsLost"]),(.5,5))
        self.assertEqual((r["audio"]["minQueueMs"],r["audio"]["restarts"]),(0,1))
        self.assertIsNone(r["audio"]["maxRefillGapMs"])
        del old["intervalGroups"],old["rawMaxMs"]
        old["intervalOverflow"]=1
        old["intervalHistogram"]["167"]-=1
        old["coalescedWindows"]=2
        r=self.run_summary([old])
        self.assertEqual(r["phaseGroups"],{})
        self.assertIsNone(r["rawMaxMs"])
        self.assertEqual((r["histogramCoverage"],r["coalescedWindows"]),(.999,2))

    def test_fair_hold_after_recovery_and_mixed_window(self):
        g=dict(phase='control',thermalProtection=False,intervals=2,intervalTotalMs=50,
               intervalHistogram={'250':2},rawMaxMs=25,longIntervals={'over50':0})
        def window(reasons):
            return dict(eligibleForSummary=True,frames=2,callbacks=2,intervalGroups=[g],
                        nextDecisionReasons={'headroom-recovery':2},thermalDecisionCallbacks=reasons,
                        timelineOverwritten=0,intervalOverflow=0,gcCollections=[0,0,0],
                        userCapCallbacks=0,menuCapCallbacks=0,textureUploads=dict(assemblies=[]),
                        syncReadback=dict(count=0,milliseconds=0),afterTenDraws=[],**g)
        r=self.run_summary([window({'fair-no-effective-quality-step':2}),
                            window({'nominal':1,'fair-no-effective-quality-step':1}),
                            window({'fair-applied-observe':2})])
        self.assertEqual(r['protectedIntervals']['intervals'],2)
        self.assertEqual(r['thermalCoverage'],dict(ceilingDecisionCallbacks=3,
                          inferredIntervals=2,ambiguousIntervals=2))
        self.assertEqual(r['phaseGroups']['control/mixed-thermal']['intervals'],2)
        self.assertEqual(r['phaseGroups']['control']['intervals'],2)
        self.assertEqual(r['intervals'],6)

    def test_audio_bursts_and_gap_context(self):
        a=summary.AudioActivity()
        for us in [1, 10000, 20000, 49999, 50001]:
            a.observe(dict(kind="CueStart", us=us, a=100))
        a.observe(dict(kind="CueStart", us=50002, a=200))
        a.observe(dict(kind="CueLock", us=52000, c=1000))
        a.observe(dict(kind="AudioRestart", us=53000))
        a.observe(dict(kind="FrameGap", us=60000, a=52000))
        a.reset()  # inactive window or overwritten timeline
        a.observe(dict(kind="FrameGap", us=72000, a=70000))
        self.assertEqual(a.result(), dict(peakCueStartsIn50ms=5, peakSameCueIn50ms=4,
                         observedGapsOver50ms=2, gapsWithFourCueStarts=1,
                         gapsWithLockAtLeast1ms=1, gapsWithRestart=1, cueSubmits=0,
                         submitsAtLeast20ms=0, maxSubmitMs=None, gapsWithSubmitAtLeast20ms=0))

    def test_slow_play_is_counted_once_per_observed_gap(self):
        a=summary.AudioActivity()
        for us,c in [(50000,20000),(99000,48560),(120000,19999)]:
            a.observe(dict(kind="CueSubmit",us=us,c=c))
        a.observe(dict(kind="FrameGap",us=130000,a=100000))
        a.observe(dict(kind="FrameGap",us=159000,a=60000))  # excludes lower bound
        a.observe(dict(kind="CueSubmit",us=180000,c=21000))
        a.reset()
        a.observe(dict(kind="FrameGap",us=215000,a=65000))
        r=a.result()
        self.assertEqual((r['cueSubmits'],r['submitsAtLeast20ms'],r['maxSubmitMs']),(4,3,48.56))
        self.assertEqual((r['gapsWithSubmitAtLeast20ms'],r['gapsWithLockAtLeast1ms']),(1,0))

    def test_partial_flush_cannot_hide_an_earlier_gap(self):
        def window(reported, sampled):
            return dict(eligibleForSummary=True, frames=1, callbacks=1, intervals=0,
                        intervalTotalMs=0, intervalHistogram={}, longIntervals={},
                        timelineOverwritten=0, intervalOverflow=0, gcCollections=[0,0,0],
                        syncReadback=dict(count=0, milliseconds=0), afterTenDraws=[],
                        textureUploads=dict(assemblies=[]), userCapCallbacks=0, menuCapCallbacks=0,
                        updates=reported, timeline=[dict(kind='Update',a=i+1,c=1000)
                                                    for i in range(sampled)])
        r=self.run_summary([window(4,2),window(1,4)])
        self.assertEqual(r['update']['stepSamples'],6)
        self.assertEqual(r['sampling']['completedCallbackSteps'],5)
        self.assertEqual(r['sampling']['missingStepSamples'],2)
        self.assertEqual(r['sampling']['surplusStepSamples'],3)
        self.assertEqual(r['sampling']['observedStepFraction'],.6)
        self.assertEqual(self.run_summary([window(29,35)])['sampling']['observedStepFraction'],1)

    def test_weighted_intervals_and_exclusion(self):
        def window(count, ms, eligible):
            return dict(eligibleForSummary=eligible,frames=count,callbacks=count+2,intervals=count,
                        intervalTotalMs=count*ms,intervalHistogram={str(round(ms*10)):count},
                        timelineOverwritten=0,intervalOverflow=0,longIntervals={'over50':0},
                        gcCollections=[1,0,0],syncReadback=dict(count=2,milliseconds=4),
                        userCapCallbacks=0,menuCapCallbacks=count,textureUploads={'assemblies':[
                            dict(assembly='Example',calls=1,bytes=24)]},afterTenDraws=[
                            dict(interaction='Tool',completed=1,maxIntervalMs=ms,missedVsync=0)],
                        deviceInput=dict(keyEdges=count, pointerMoves=count + 1, buttonEdges=2, scrollEvents=3),
                        firstFairSeconds=8)
        r=self.run_summary([dict(format=2,measurementRevision=9,aotProfile='bcl'),
                            window(99,16.7,True),window(1,83.3,True),window(300,100,False)])
        self.assertEqual((r['eligibleWindows'],r['excludedInactiveWindows']),(2,1))
        self.assertEqual(r['p95UpperMs'],16.7)
        self.assertAlmostEqual(r['deliveredFPS'],100000/(99*16.7+83.3))
        self.assertEqual(r['gc'],[2,0,0])
        self.assertEqual(r['deviceInput'],dict(keyEdges=100,pointerMoves=102,buttonEdges=4,scrollEvents=6))
        previous = window(30, 33.3, True)
        del previous['deviceInput']
        self.assertIsNone(self.run_summary([previous])['deviceInput'])
        self.assertEqual((r['syncReadbacks'],r['syncMilliseconds']),(4,8))
        self.assertEqual(r['uploadTop5'][0]['bytes'],48)
        self.assertEqual(r['afterTenDraws']['Tool']['maxIntervalMs'],83.3)


if __name__ == '__main__':
    unittest.main()
