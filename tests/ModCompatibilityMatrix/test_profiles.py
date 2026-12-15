from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
import json

from individual import build,save
from suite import validate
from matrix import verify_controls
from unittest.mock import patch


def sample(uid, required=None):
    deps = [dict(UniqueID=x,IsRequired=True) for x in (required or [])]
    row=dict(UniqueID=uid, Enabled=True,PendingDelete=False,ContentPackFor=None,
             Key="b"*32,Dependencies=deps)
    return dict(Id=uid,n=1,entry=row,error=None,linked=True),Path(".")


class Profiles(unittest.TestCase):
    def setUp(self):
        self.data={"a":sample("A",["CP"]),"b":sample("B"),"cp":sample("CP")}
        td=TemporaryDirectory()
        self.addCleanup(td.cleanup)
        self.folder=Path(td.name)/"cases"

    def test_shared_controls_only_when_dependencies_match(self):
        runs,targets,profiles,_=build(self.data,["A","B"],{})
        self.assertEqual(len(profiles),2)
        self.assertIn((),profiles)
        self.assertIn(("CP",),profiles)
        self.assertEqual(sum(len(v) for v in targets.values()),2)
        save(self.folder,runs,targets,profiles)
        with patch("suite.verify_batches", return_value=(3,4)):
            self.assertEqual(validate(self.folder,self.data),(3,4))
        with self.assertRaises(FileExistsError):
            save(self.folder,runs,targets,profiles)

    def test_optional_companions_added_to_control(self):
        _,_,profiles,_=build(self.data,["A","B"],{"b":["CP"]})
        self.assertEqual(len(profiles),1)
        self.assertEqual(len(profiles[("CP",)]),2)

    def test_reject_extra_mod_in_positive(self):
        runs,targets,profiles,_=build(self.data,["A"],{})
        save(self.folder,runs,targets,profiles)
        next(iter(runs.values())).append("B")
        (self.folder/"profile-001/run.json").write_text(json.dumps(runs))
        with self.assertRaisesRegex(ValueError,"more than one"):
            validate(self.folder,self.data)

    def test_missing_control_preserves_trial_without_counting_effect(self):
        row=dict(uid="A", token="onefarm", checks={"effect":("hit","hit")},
                 reload=True, checked=True)
        verify_controls([row],{"onefarm":["A"]},self.folder,self.folder/"controlfarm")
        self.assertTrue(row["reload"])
        self.assertEqual(row["inputMatch"],"invalid-control")
        self.assertFalse(row["confirmedDelta"])
        self.assertFalse(row["isolatedDelta"])

    def test_missing_target_cycle_or_duplicate(self):
        for ids in (["Unknown"],["A","a"]):
            with self.assertRaises(ValueError):
                build(self.data,ids,{})
        self.data["cp"]=sample("CP",["A"])
        with self.assertRaisesRegex(ValueError,"own control"):
            build(self.data,["A"],{})
