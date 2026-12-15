import unittest

from comparison import compare_inputs
from evidence import Session, evaluate, check_pair, compare_control


def phase(reload=False, text="", version="1.2.0", state="loaded", error="", trace=""):
    pid = 103 if reload else 101
    day = 2 if reload else 1
    events = [
        f"ready first pid={pid}", "fixture isolated", "SaveLoaded", "DayStarted",
        f"registry Example.Widget {version}", f"world day={day} map=FarmHouse frame=5"
    ]
    if text:
        events.append(text)
    if not reload:
        events.extend(["NewDay", "Saving", "Saved", "DayStarted"])
    events.append(f"ready finished stage={'reload' if reload else 'overnight'} day=2 farmer=ok item=ok")
    host = dict(worldReady=True, smapiVerified=True)
    diag = dict(Phase="ready", RunID=str(pid), ModsReady=True, SafeMode=False,
                Mods=[dict(UniqueID="Example.Widget", State=state, LastError=error, Version=version)])
    return Session("\n".join(f"{i} {e}" for i,e in enumerate(events)),diag,host,
                   "[00:00:00 INFO  SMAPI] test\n"+trace)


def score(a,b):
    return evaluate(a,b,"Example.Widget","1.2","My Widget")


class Tests(unittest.TestCase):
    def test_new_process(self):
        self.assertEqual(check_pair(phase(), phase(True)), (True,True))
        self.assertEqual(check_pair(phase(), phase()), (True,False))

    def test_missing_save(self):
        first = phase()
        first.events.remove("Saved")
        self.assertEqual(check_pair(first,phase(True)), (False,False))

    def test_missing_second(self):
        self.assertTrue(score(phase(),None)["night"])
        self.assertFalse(score(phase(),None)["reload"])

    def test_wrong_day(self):
        b = phase(True)
        b.day = "1"
        self.assertFalse(score(phase(),b)["reload"])

    def test_different_version(self):
        self.assertTrue(score(phase(),phase(True))["reload"])
        for version in ("1.2.1","1.2.0-beta","1.2.0+test"):
            self.assertFalse(score(phase(version=version),phase(True))["night"])

    def test_healthy_registry_cannot_mask_errors(self):
        for a in (phase(state="entry-failed"), phase(error="event failed"),
                  phase(trace="[00:00:01 ERROR Content Patcher] Could not load content pack 'My Widget'"),
                  phase(trace='[00:00:01 WARN  Content Patcher] Can\'t apply data patch "My Widget > map"')):
            report = score(a,phase(True))
            self.assertFalse(report["reload"])
            self.assertTrue(report["groupReload"])

    def test_support_only_does_not_prove_code_behavior(self):
        for key in ("gluttony-assets-only", "calcifer-services-only"):
            hit = f"feature Example.Widget {key} hit"
            result = score(phase(text=hit), phase(True, hit))
            self.assertTrue(result["reload"])
            self.assertEqual(result["checks"][key], ("hit", "hit"))
            self.assertTrue(result["supportOnly"])
            self.assertFalse(result["checked"])

        hit = "feature Example.Widget farmer-only hit"
        self.assertTrue(score(phase(text=hit), phase(True, hit))["checked"])

    def test_feature_requires_both(self):
        hit = "feature Example.Widget stock hit"
        self.assertTrue(score(phase(text=hit),phase(True,hit))["checked"])
        for text in ("","feature Example.Widget stock miss","feature Example.Widget stock exception ArgumentException"):
            self.assertFalse(score(phase(text=hit),phase(True,text))["checked"])

    def test_cp_display_name(self):
        first = phase(trace='[00:00:01 WARN  Content Patcher] Failed to apply data patch "(CP)Widget > part"')
        self.assertEqual(first.status("Example.Widget","1.2","[CP]Widget")[0],"patch-warning")

    def test_unrelated_not_attributed(self):
        a = phase(trace="[00:00:01 ERROR Other Widget] crashed")
        self.assertTrue(score(a,phase(True))["reload"])
        self.assertFalse(score(a,phase(True))["checked"])

    def test_missing_evidence(self):
        first = phase()
        first.events = [ev for ev in first.events if not ev.startswith("registry ")]
        self.assertFalse(score(first,phase(True))["night"])

    def test_control_must_be_negative(self):
        hit="feature Example.Widget stock hit"
        observed=score(phase(text=hit),phase(True,hit))
        for state in ["miss","hit","exception",""]:
            text=("feature Example.Widget stock "+state) if state else ""
            controls=phase(text=text),phase(True,text)
            self.assertFalse(compare_control(observed,"Example.Widget",*controls))
            for control in controls:
                control.mods.clear()
            self.assertEqual(compare_control(observed,"Example.Widget",*controls),state=="miss")

    def test_only_exact_package_directory_is_evidence(self):
        key = "abc1" * 8
        path = "Game/Mods/StarDuo/" + key + "/assets/silent.ogg"
        for source in ("/tmp/" + path, "C:\\" + path.replace("/", "\\")):
            bad = phase(trace="[00:00:01 ERROR game] Error loading sound: " + source)
            self.assertEqual(bad.status("Example.Widget","1.2","My Widget",key),
                             ("asset-error","Game failed loading package asset assets/silent.ogg"))
            for other in (None, key[:-1], "a"*32):
                self.assertEqual(bad.status("Example.Widget","1.2","My Widget",other)[0],"ok")
            self.assertFalse(evaluate(phase(),phase(True,trace=bad.log[-1]),
                                      "Example.Widget","1.2","My Widget",key)["reload"])

    def test_duplicate_feature_event_is_inconclusive(self):
        first = phase(text="feature Example.Widget stock miss")
        first.events.append("feature Example.Widget stock hit")
        self.assertFalse(score(first,phase(True,"feature Example.Widget stock hit"))["checked"])

    def test_match_checks_actual_inputs(self):
        common = {"starduoqa.scenecheck":"v1", "cp":"v2"}
        ref = dict(runtime="236",farm="abc",packages=common)
        act = dict(ref,packages={**common, "a":42})
        self.assertEqual(compare_inputs(act,ref,["A"]),"single")
        for field in ("runtime", "farm"):
            self.assertEqual(compare_inputs({**act,field:"new"},ref,["A"]),field+"-changed")
        for key,reason in (("starduoqa.scenecheck","probe-changed"),("cp","prerequisite-changed")):
            other = dict(ref,packages={**common,key:"different"})
            self.assertEqual(compare_inputs(act,other,["a"]),reason)
        extra = dict(ref,packages={**common,"a":42,"b":43})
        self.assertEqual(compare_inputs(extra,ref,["a"]),"different-mods")
        self.assertEqual(compare_inputs(extra,ref,["a","b"]),"group")
        self.assertEqual(compare_inputs(act,ref,["a","b"]),"missing-target")
        self.assertEqual(compare_inputs(act,act,["a"]),"unexpected-target")
        self.assertEqual(compare_inputs(None,ref,["a"]),"unverified")

    def test_reused_run_is_invalid(self):
        a,b = phase(),phase(True)
        b.run = a.run
        self.assertEqual(check_pair(a,b), (True,False))


if __name__ == "__main__":
    unittest.main()
