"""Offline verification of the actual input pair, in addition to effect assertions."""
import hashlib
import json
import re


def _hash(path):
    if path.is_symlink():
        raise ValueError("unexpected reference in test input")
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def _registry(session):
    rows = {}
    for event in session.events:
        if not event.startswith("registry "):
            continue
        _, uid, version = event.split()
        key = uid.casefold()
        if key in rows:
            raise ValueError("ambiguous registration")
        rows[key] = version
    if not rows or set(rows) != set(session.mods):
        raise ValueError("host / game registration mismatch")
    return rows


def describe(directory, phases):
    """Hash original save inputs only. The probe writes into a separate tree."""
    name = directory.name
    if not re.fullmatch("[a-z]{6,16}", name):
        raise ValueError("invalid run")
    info = []
    for prefix, phase in zip(("write","reload"), phases, strict=True):
        meta = json.loads((directory / (prefix + name + ".check")).read_text())
        if not phase or not phase.valid or phase.errors or meta["status"] != "done" or str(meta["pid"]) != phase.pid:
            raise ValueError("incomplete or unhealthy session")
        info.append((meta["smapi"],meta["probe"],meta["build"],_registry(phase)))
    if len(info) != 2 or info[0] != info[1]:
        raise ValueError("inputs changed during restart")
    api, probe, build, loaded = info[0]
    cache = directory / "cache"
    if _hash(cache / "Game/StardewModdingAPI.dll") != api:
        raise ValueError("runtime fingerprint mismatch")
    game = _hash(cache / "Game/Stardew Valley.dll")
    slots = list((cache / "Saves").glob("*/SaveGameInfo"))
    if len(slots) != 1:
        raise ValueError("expected single input farm")
    base = slots[0].parent
    hashes = tuple((p.name,_hash(p)) for p in sorted(base.iterdir()) if p.is_file())
    if not (base / base.name).is_file():
        raise ValueError("missing input farm")
    library = cache / "ModLibrary"
    catalog = json.loads((library / "catalog.json").read_text())
    entries = {}
    for item in catalog:
        uid = item["UniqueID"].casefold()
        if uid not in loaded:
            continue
        key = item["Key"]
        if uid in entries or not re.fullmatch("[0-9a-f]{32}", key):
            raise ValueError("unexpected package directory")
        package = library / "Packages" / key
        dll = item["EntryDll"]
        if dll and ("/" in dll or "\\" in dll):
            raise ValueError("unexpected library path")
        binary = _hash(package / dll) if dll else None
        entries[uid] = (loaded[uid], _hash(package / "manifest.json"), binary)
    if set(entries) != set(loaded) or entries["starduoqa.scenecheck"][2] != probe:
        raise ValueError("probe or package mismatch")
    return dict(runtime=(game,api,build), farm=hashes, packages=entries)


def compare_inputs(actual, baseline, ids):
    """The only difference should be the declared target set. Never infer isolation from a plan."""
    if not actual or not baseline:
        return "unverified"
    for field in ("runtime","farm"):
        if actual[field] != baseline[field]:
            return field + "-changed"
    targets = {x.casefold() for x in ids}
    if not targets or targets.intersection(baseline["packages"]):
        return "unexpected-target"
    without = {k:v for k,v in actual["packages"].items() if k not in targets}
    if not targets.issubset(actual["packages"]):
        return "missing-target"
    if set(without) != set(baseline["packages"]):
        return "different-mods"
    for name in without:
        if name != "starduoqa.scenecheck" and without[name] != baseline["packages"][name]:
            return "prerequisite-changed"
    if without != baseline["packages"]:
        return "probe-changed"
    return "single" if len(targets) == 1 else "group"
