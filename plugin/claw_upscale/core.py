"""High-level operations shared by the CLI and the agent: cached scan of every
installed game, plan, apply, rollback, pre-launch check and post-launch verdicts."""
import json
import os
import time

from . import data_root, games as games_mod, detect, compat, components, install, plan as plan_mod

SCAN_VERSION = 5


def _read(name, default):
    try:
        return json.loads((data_root() / name).read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return default


def _write(name, value):
    path = data_root() / name
    tmp = path.with_suffix(".tmp")
    tmp.write_text(json.dumps(value, indent=1, ensure_ascii=False), encoding="utf-8")
    os.replace(tmp, path)


def load_scan():
    data = _read("scan.json", {})
    return data.get("games", {}) if data.get("version") == SCAN_VERSION else {}


def scan(refresh=False, only=None):
    """Detect every installed game. Cached per game; a game is rescanned when its
    exe changed (size/mtime), when asked, or when it is new."""
    cached = load_scan()
    placed = install.placed_paths()
    out = {}
    for game in games_mod.all_games():
        if only and game["key"] != only:
            if game["key"] in cached:
                out[game["key"]] = cached[game["key"]]
            continue
        old = cached.get(game["key"])
        if old and not refresh and old.get("root") == game["root"] and old.get("exe") and \
                detect._stamp(old["exe"]) == old.get("exe_stamp"):
            out[game["key"]] = old
            continue
        result = detect.detect(game, placed)
        result["scanned_at"] = int(time.time())
        out[game["key"]] = result
    _write("scan.json", {"version": SCAN_VERSION, "at": int(time.time()), "games": out})
    return out


def runtime_records():
    return _read("runtime.json", {})


def record_runtime(key, values):
    data = runtime_records()
    data[key] = {**data.get(key, {}), **values, "at": int(time.time())}
    _write("runtime.json", data)


def verdicts():
    return _read("state.json", {})


def set_verdict(key, **values):
    data = verdicts()
    data[key] = {**data.get(key, {}), **values, "at": int(time.time())}
    _write("state.json", data)


def settings():
    return {"channel": "stable", "profile": "xess", "fg": "auto", **_read("settings.json", {})}


def make_plan(key, channel=None, profile=None, fg=None, force=False, scan_entry=None, ratio=None):
    prefs = settings()
    entry = scan_entry or scan(only=key).get(key)
    if not entry:
        raise LookupError(key)
    per_game = prefs.get("games", {}).get(key, {})
    channel = channel or per_game.get("channel") or prefs["channel"]
    profile = profile or per_game.get("profile") or prefs["profile"]
    fg = fg or per_game.get("fg") or prefs["fg"]
    placed = [p for p in install.placed_paths()]
    existing = plan_mod.existing_names(entry["exe_dir"], placed) if entry.get("exe_dir") else set()
    p = plan_mod.make_plan(entry, channel, profile, fg, compat.load(), runtime_records().get(key),
                           existing, force, ratio or per_game.get("ratio"))
    v = verdicts().get(key, {})
    if v.get("verdict") == "incompatible" and not force:
        p.update(status="blocked", reasons=[f"上次验证失败: {v.get('why', '')}"])
    return p


def apply(key, **kw):
    p = make_plan(key, **kw)
    comps = components.ensure_all(p["channel"])
    entry = load_scan().get(key)
    result = install.apply(p, comps, entry)
    # a fresh injection starts a fresh verdict: no run (session) yet
    data = verdicts()
    data[key] = {"verdict": "applied", "why": "", "version": comps["optiscaler"]["tag"], "at": int(time.time())}
    _write("state.json", data)
    return {"plan": p, **result}


def rollback(key):
    res = install.rollback(key)
    if res.get("rolled_back"):
        set_verdict(key, verdict="rolled_back" if res.get("clean") else "rollback_incomplete")
    return res


def pre_launch(key):
    """Call before starting a game: re-validates our files; repairs after a game update."""
    res = install.check(key)
    if not res["installed"]:
        return {"installed": False}
    man = res["manifest"]
    if man.get("exe_stamp") and detect._stamp(man["exe"]) != man.get("exe_stamp"):
        scan(only=key, refresh=True)  # the game was updated: look again
    if res["problems"]:
        return {"installed": True, **install.repair(key)}
    return {"installed": True, "ok": True}


def table(results=None, plans=None):
    """Readable status table of all games."""
    results = results if results is not None else load_scan()
    rows = []
    for key, s in sorted(results.items(), key=lambda kv: kv[1]["name"].casefold()):
        p = (plans or {}).get(key)
        status = p["status"] if p else ""
        rows.append({
            "game": s["name"], "key": key,
            "api": "/".join(s.get("api") or []) or "?",
            "inputs": ", ".join(f"{f} {s['versions'].get(f, '')}".strip() for f in s.get("features", [])
                                if f in ("DLSS", "DLSS1", "DLSSG", "XeSS", "XeFG", "FSR3.1", "FSR3", "FSR2", "FSRFG")) or "-",
            "anti_cheat": "/".join(s.get("anti_cheat") or []) or "-",
            "status": status,
            "why": "; ".join(p.get("reasons", [])) if p else "",
            "proxy": p.get("proxy", "") if p else "",
            "fg": p.get("fg", "") if p else "",
            "exe": os.path.relpath(s["exe"], s["root"]) if s.get("exe") else "-",
        })
    return rows
