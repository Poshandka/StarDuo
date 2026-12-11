import importlib.util
import json
from pathlib import Path
import tempfile
import unittest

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
