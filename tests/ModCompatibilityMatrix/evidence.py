"""Conservative evidence checks. Does not import any Mod or execute any game code."""
import json
import re
from pathlib import Path


class Session:
    def __init__(self, events, diagnostics, host, smapi):
        self.events = [line.split(" ", 1)[1] for line in events.splitlines()
                       if re.fullmatch(r"[0-9]+ .+", line)]
        self.mods = {row["UniqueID"].casefold(): row for row in diagnostics.get("Mods", [])}
        self.run = diagnostics.get("RunID")
        self.log = smapi.splitlines()
        self.errors = [line for line in self.log if re.match(r"^\[[^\]]+ ERROR ", line)]
        self.pid = self._one(r"ready first pid=(\d+)")
        self.day = self._one(r"world day=(-?\d+) map=\S+ frame=[1-9]\d*")
        self.valid = bool(self.pid and self.run and not diagnostics.get("SafeMode") and
                          diagnostics.get("ModsReady") and diagnostics.get("Phase") == "ready" and
                          host.get("worldReady") and host.get("smapiVerified") and
                          self.day is not None and self.log and
                          not any(e.startswith("error ") for e in self.events) and
                          self.order("fixture isolated", "SaveLoaded", "DayStarted", "world day="))

    def _one(self, pattern):
        rows = [m.group(1) for e in self.events if (m := re.fullmatch(pattern, e))]
        return rows[0] if len(rows) == 1 else None

    def order(self, *prefixes):
        events = iter(self.events)
        return all(any(e.startswith(prefix) for e in events) for prefix in prefixes)

    def status(self, uid, version, name, package_key=None):
        row = self.mods.get(uid.casefold(), {})
        state = row.get("State", "missing")
        # SMAPI presents a two-part manifest version as x.y.0. Do not collapse
        # prereleases, metadata, or differing patch numbers into the same ID.
        actual = row.get("Version")
        version_ok = actual == version or (re.fullmatch(r"\d+\.\d+", version) and actual == version + ".0")
        registry = f"registry {uid} {actual}".casefold()
        exact = sum(e.casefold() == registry for e in self.events) == 1
        if state not in {"loaded", "content-pack"}:
            return state, row.get("Reason") or row.get("LastError") or state
        if not version_ok or not exact:
            return "identity", "registry/version mismatch"
        if row.get("LastError"):
            return "callback-error", row["LastError"]
        # A content pack may be registered even when its framework rejected
        # its data. Attribute only a direct ID or exact display-name match.
        for line in self.log:
            if not re.match(r"^\[.+? (?:ERROR|WARN) +", line):
                continue
            who, _, message = line.partition("] ")
            direct = who.casefold().endswith(" " + name.casefold())
            # Content Patcher displays the optional [CP] prefix as (CP).
            alternate = re.sub(r"^\[CP\]", "(CP)", name, flags=re.I)
            match = any(tag.casefold() in message.casefold() for tag in (
                f"'{name}'", f'"{name} >', f"'{alternate}'", f'"{alternate} >', f"'{uid}'", f'"{uid} >'))
            # Some asset failures are attributed to "game", not the mod.
            # Only accept an exact, validated package directory in the path.
            # A basename such as silent.ogg isn't sufficient evidence.
            if (package_key and re.fullmatch("[0-9a-fA-F]{32}", package_key)
                    and who.casefold().endswith(" game") and " ERROR " in who):
                normalized = message.replace("\\", "/")
                marker = "/mods/starduo/" + package_key.casefold() + "/"
                pos = normalized.casefold().find(marker)
                if pos >= 0:
                    asset = normalized[pos+len(marker):].strip(" '\"")
                    if asset and ".." not in asset.split("/"):
                        return "asset-error", "Game failed loading package asset " + asset
            if not direct and not match:
                continue
            if " ERROR " in who:
                return "reported-error", message
            if re.search(r"can.t apply|couldn.t |failed to |can.t load|ignored (?:patch|content)|invalid (?:patch|token)", message, re.I):
                return "patch-warning", message
        return "ok" if self.valid else "incomplete", ""

    def checks(self, uid):
        prefix = f"feature {uid} "
        values = {}
        for event in self.events:
            if event.casefold().startswith(prefix.casefold()):
                fields = event[len(prefix):].split()
                if fields:
                    name = fields[0]
                    values[name] = "ambiguous" if name in values or len(fields) < 2 else fields[1]
        return values


def check_pair(first, second):
    """Verify a single fixture token. The caller binds both files by that token."""
    if not first.valid or not first.order("world day=", "NewDay", "Saving", "Saved", "DayStarted"):
        return False, False
    expected = int(first.day) + 1
    night = f"ready finished stage=overnight day={expected} farmer=ok item=ok"
    if not first.order("Saved", "DayStarted", night) or night not in first.events:
        return False, False
    reload = bool(second and second.valid and second.pid != first.pid and second.run != first.run
                  and int(second.day) == expected and "NewDay" not in second.events and
                  f"ready finished stage=reload day={expected} farmer=ok item=ok" in second.events)
    return True, reload


def read_phase(folder, token, phase):
    if not re.fullmatch("[a-z]{6,16}", token) or phase not in ("write", "reload"):
        raise ValueError("invalid session")
    def read(suffix):
        return (Path(folder) / (phase + token + suffix)).read_text(encoding="utf-8-sig", errors="replace")
    return Session(read(".txt"), json.loads(read(".mods.json")), json.loads(read(".host.json")), read(".smapi"))


def evaluate(first, second, uid, version, name, package_key=None):
    start, issue = first.status(uid, version, name, package_key)
    restart, followup = second.status(uid, version, name, package_key) if second else ("unverified", "")
    night, reload = check_pair(first, second)
    loaded = start == "ok"
    original = first.checks(uid)
    reread = second.checks(uid) if second else {}
    checks = {k: (original.get(k), reread.get(k)) for k in sorted(original.keys() | reread.keys())}
    # Empty entry points can still ship working content packs or helper
    # services. Preserve their observations without crediting executable play.
    support_only = bool(checks) and all(
        key.endswith(("-services-only", "-assets-only")) for key in checks)
    confirmed = loaded and reload and restart == "ok"
    return dict(first=start, second=restart, issue=issue or followup,
                groupNight=night, groupReload=reload, night=loaded and night, reload=confirmed,
                checks=checks, supportOnly=support_only, checked=bool(confirmed and checks and not support_only and
                                           all(x == ("hit", "hit") for x in checks.values())))


def compare_control(result, uid, first, second):
    """A feature also present without the target mod cannot be attributed to it.

    Controls must use the same farm, host and dependencies. Verify those inputs
    separately. Missing observations and errors never count as a negative.
    """
    if not result.get("checked") or not check_pair(first, second)[1]:
        return False
    if (first.errors or second.errors or uid.casefold() in first.mods or uid.casefold() in second.mods):
        return False
    a, b = first.checks(uid), second.checks(uid)
    return bool(result["checks"]) and all(
        (a.get(key),b.get(key)) == ("miss","miss") for key in result["checks"])
