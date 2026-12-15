"""Synthetic conditions only. Real CP maps are always external inputs."""
import hashlib
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

source = Path(__file__).resolve().parents[2] / "packaging/compat/flooded_town.py"
spec = importlib.util.spec_from_file_location("flooded_town", source)
adapter = importlib.util.module_from_spec(spec)
spec.loader.exec_module(adapter)


class TestFloodedTown(unittest.TestCase):
    def test_unknown_input_is_rejected(self):
        with self.assertRaises(ValueError):
            adapter.adapt("mapedits.json", '{"Changes":[]}')

    def test_conditions_and_routes(self):
        data = json.dumps({"Changes": [
            {"When": {"EnableTown": True}},
            {"When": {"Enablejibb.CommunityCenter": True, "Joja": False}},
            {"When": {"EnableBus": True}},
        ]})
        entry = (hashlib.sha256(data.encode()).hexdigest(), 2)
        with patch.dict(adapter.FILES, {"destinations.json": entry}):
            changes = json.loads(adapter.adapt("destinations.json", data))["Changes"]
        condition = "HasMod |contains=Jessebot.Tsunami"
        self.assertEqual(changes[0]["When"], {"EnableTown": True, condition: False})
        self.assertEqual(changes[1]["When"], {"Enablejibb.CommunityCenter": True, "Joja": False, condition: False})
        self.assertEqual(changes[2]["When"], {"EnableBus": True})
        self.assertEqual(changes[3]["When"], {condition: True})
        self.assertEqual(changes[3]["Entries"], {"Town": None, "jibb.CommunityCenter": None})

    def test_preserve_copies(self):
        with tempfile.TemporaryDirectory() as d:
            a, b, out = (Path(d) / name for name in ("a", "b", "out"))
            a.mkdir()
            b.mkdir()
            out.write_text("untouched")
            with self.assertRaises(FileExistsError):
                adapter.prepare(a, b, out)
            with self.assertRaises(ValueError):
                adapter.prepare(a, b, a / "bad")
            self.assertEqual(out.read_text(), "untouched")
            self.assertFalse(list(a.iterdir()))
