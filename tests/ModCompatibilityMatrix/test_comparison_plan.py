import unittest

from matrix import comparison_plan
from comparison import compare_inputs


class ComparisonPlanTests(unittest.TestCase):
    def test_dependency_counted_once_but_not_mistaken_for_isolation(self):
        targets = {"apples": ["A"], "oranges": ["CP"]}
        plan = {"apples": ["A", "CP"], "oranges": ["cp"], "controlfarm": []}
        differences = comparison_plan(targets, plan)
        self.assertEqual(differences, {"apples": ["a", "cp"], "oranges": ["cp"]})
        baseline = dict(runtime=1, farm=1, packages={"qa": 1})
        actual = dict(baseline, packages={"qa": 1, "a": 2, "cp": 3})
        self.assertEqual(compare_inputs(actual, baseline, differences["apples"]), "group")
        actual["packages"]["surprise"] = 4
        self.assertEqual(compare_inputs(actual, baseline, differences["apples"]), "different-mods")

    def test_common_control_prerequisite_excluded_from_difference(self):
        plan = {"controlfarm": ["CP"], "apples": ["a", "cp"]}
        self.assertEqual(comparison_plan({"apples": ["A"]}, plan), {"apples": ["a"]})

    def test_invalid_or_ambiguous_groups(self):
        for invalid in ({"apples": ["other"]}, {"apples": ["a", "A"]}, {"apples": "a"},
                        {"apples": ["a"], "extra": []}, {"apples": ["a"], "controlfarm": ["a"]},
                        {"apples": ["a"], "controlfarm": ["cp"]}, {}):
            with self.subTest(plan=invalid), self.assertRaises(ValueError):
                comparison_plan({"apples": ["a"]}, invalid)
