"""High-level operations shared by the CLI and the agent: cached scan of every
installed game, plan, apply, rollback, pre-launch check and post-launch verdicts."""
import json
import os
import threading
import time

from . import data_root, games as games_mod, detect, compat, components, install, plan as plan_mod

SCAN_VERSION = 5
LOCK = threading.RLock()   # apply / rollback / upgrade, from the agent and the watcher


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


def apply(key, offline=False, **kw):
    p = make_plan(key, **kw)
    comps = components.ensure_all(p["channel"], offline=offline)
    entry = load_scan().get(key)
    result = install.apply(p, comps, entry)
    _record_components(key, comps)
    # a fresh injection starts a fresh verdict: no run (session) yet
    data = verdicts()
    data[key] = {"verdict": "applied", "why": "", "version": comps["optiscaler"]["tag"], "at": int(time.time())}
    _write("state.json", data)
    return {"plan": p, **result}


# ---- following official stable releases (12-17 jinyu: 自动换) ------------------------------------
# A newer OptiScaler / fakenvapi / OptiPatcher stable release that the agent has already downloaded and
# verified replaces the injected one while the game is not running (agent start after the download,
# after the game exits): originals restored first (rollback is checked byte for byte), then the new files
# with the same plan settings. Any failure puts the previous version back. A crash on the new version
# goes back to the previous one too, and that release is skipped for this game. Never at launch time:
# the library calls note_game_launch after Steam was asked to start the game, so files could be in use.

COMPONENTS = {"optiscaler": "optiscaler-stable", "fakenvapi": "fakenvapi", "optipatcher": "optipatcher"}


def _comp_entry(entry):
    return {k: entry[k] for k in ("tag", "asset", "dir", "files", "sha256", "verified") if k in entry}


def _record_components(key, comps, previous=None):
    man = install.load_manifest(key)
    if not man or man.get("state") != "applied":
        return
    man["components"] = {k: _comp_entry(comps[k]) for k in COMPONENTS if isinstance(comps.get(k), dict)}
    if previous:
        man["previous"] = previous
    else:
        man.pop("previous", None)
    install._save_manifest(key, man)


def _installed_components(man):
    """What the injection was made from; manifests from before 12-17 only know OptiScaler's tag."""
    comps = dict(man.get("components") or {})
    if "optiscaler" not in comps and (man.get("want") or {}).get("version"):
        import re
        tag = man["want"]["version"]
        folder = data_root() / "cache" / ("optiscaler-stable-" + re.sub(r"[^\w.\-]", "_", tag))
        if folder.is_dir():
            files = {p.relative_to(folder).as_posix(): "" for p in sorted(folder.rglob("*")) if p.is_file()}
            comps["optiscaler"] = {"tag": tag, "dir": str(folder), "files": files}
        else:
            comps["optiscaler"] = {"tag": tag}
    return comps


def newer_components(key):
    """{component: (installed tag, cached newer tag)} for an applied stable-channel game, else None."""
    man = install.load_manifest(key)
    if not man or man.get("state") != "applied":
        return None
    want = man.get("want") or {}
    if want.get("channel", "stable") != "stable":
        return None
    reg = components.load_registry()
    have = _installed_components(man)
    skip = set(settings().get("games", {}).get(key, {}).get("skipTags") or [])
    changed = {}
    for name, reg_name in COMPONENTS.items():
        if name != "optiscaler" and not want.get(name):
            continue
        cur, old = reg.get(reg_name), (have.get(name) or {}).get("tag")
        if cur and old and cur.get("tag") != old and cur["tag"] not in skip and os.path.isdir(cur.get("dir", "")):
            changed[name] = (old, cur["tag"])
    return changed or None


def _ini_values(text):
    out, section = {}, None
    for line in text.splitlines():
        t = line.strip()
        if t.startswith("[") and t.endswith("]"):
            section = t[1:-1]
        elif section and "=" in t and not t.startswith(";"):
            k, v = t.split("=", 1)
            out[(section.lower(), k.strip().lower())] = (section, k.strip(), v.strip())
    return out


def _read_text(path):
    try:
        return open(path, encoding="utf-8", errors="replace").read()
    except OSError:
        return None


def _user_ini_changes(man, previous, plan):
    """What was changed in OptiScaler's own menu (Save INI) against what we wrote: carried to the new release."""
    game = _read_text(os.path.join(man["exe_dir"], "OptiScaler.ini"))
    template = _read_text(os.path.join((previous.get("optiscaler") or {}).get("dir", ""), "OptiScaler.ini"))
    if not game or not template:
        return {}
    ours, now = _ini_values(install.build_ini(template, plan)), _ini_values(game)
    return {k: v for k, v in now.items() if k in ours and ours[k][2] != v[2]}


def _carry_ini(man, changes):
    path = os.path.join(man["exe_dir"], "OptiScaler.ini")
    text = _read_text(path)
    if not changes or not text:
        return
    have = _ini_values(text)   # only keys the new release still has
    values = {}
    for k, (sec, name, value) in changes.items():
        if k in have:
            values.setdefault(have[k][0], {})[have[k][1]] = value
    if values:
        with open(path, "w", encoding="utf-8") as f:
            f.write(install.set_ini(text, values))


def _plan_for(key, prefs):
    return make_plan(key, profile=prefs.get("profile") or "xess", fg=prefs.get("fg") or "off",
                     ratio=prefs.get("ratio"), force=True)


def upgrade(key, log=lambda *_: None):
    """Swap the injected files for the cached newer release; returns {"upgraded": {...}} / {"failed": ..} / None."""
    changed = newer_components(key)
    if not changed:
        return None
    man = install.load_manifest(key)
    previous = _installed_components(man)
    current = components.ensure_all("stable", offline=True)
    prefs = settings().get("games", {}).get(key, {})
    p = _plan_for(key, prefs)
    entry = load_scan().get(key)
    prev = {k: v for k, v in previous.items() if v.get("dir") and os.path.isdir(v["dir"]) and v.get("files")}
    if p["status"] != "ready" or "optiscaler" not in prev:
        return None   # nothing to go back to if the new one fails: leave it as it is
    ini_changes = _user_ini_changes(man, prev, p)
    try:
        back = install.rollback(key)
        if back.get("errors"):
            raise RuntimeError(f"还原游戏文件没对上: {back['errors'][:3]}")
        if not back.get("clean"):
            log(f"upgrade {key}: game folder changed since injection (saves / logs): {back.get('diff')}")
        install.apply(p, current, entry)
        problems = install.check(key)["problems"]
        if problems:
            raise RuntimeError(f"新版本文件校验失败: {problems[:3]}")
        _carry_ini(man, ini_changes)
    except Exception as exc:
        log(f"upgrade {key} failed, back to the previous version: {exc!r}")
        install.rollback(key)
        old = {**current, **prev}
        install.apply(p, old, entry)
        _carry_ini(man, ini_changes)
        _record_components(key, old)
        return {"failed": str(exc)}
    _record_components(key, current, previous=prev)
    tag = current["optiscaler"]["tag"]
    set_verdict(key, verdict="applied", why="", version=tag, session=None, upgradedFrom=changed)
    data = _read("settings.json", {})
    games = data.setdefault("games", {})
    games[key] = {**games.get(key, {}), "upgradeNotice": tag}
    _write("settings.json", data)
    log(f"upgrade {key}: {changed}")
    return {"upgraded": changed}


def settle_upgrade(key):
    """A clean run on the upgraded release: a later crash is the game's own, not the upgrade's."""
    man = install.load_manifest(key)
    if man and man.get("previous"):
        man.pop("previous")
        install._save_manifest(key, man)


def revert_upgrade(key, log=lambda *_: None):
    """The game crashed on a freshly upgraded release: back to the previous one and skip that release."""
    man = install.load_manifest(key)
    previous = (man or {}).get("previous")
    if not previous or "optiscaler" not in previous:
        return None
    bad = (man.get("components") or {}).get("optiscaler", {}).get("tag")
    current = components.ensure_all("stable", offline=True)
    p = _plan_for(key, settings().get("games", {}).get(key, {}))
    ini_changes = _user_ini_changes(man, man.get("components") or {}, p)
    install.rollback(key)
    old = {**current, **previous}
    install.apply(p, old, load_scan().get(key))
    _carry_ini(man, ini_changes)
    _record_components(key, old)
    data = _read("settings.json", {})
    games = data.setdefault("games", {})
    g = games.setdefault(key, {})
    g["skipTags"] = sorted(set(g.get("skipTags") or []) | ({bad} if bad else set()))
    g.pop("upgradeNotice", None)
    _write("settings.json", data)
    set_verdict(key, verdict="applied", why=f"{bad} 崩溃过，已退回 {previous['optiscaler']['tag']}", session=None)
    log(f"upgrade {key}: crashed on {bad}, back to {previous['optiscaler']['tag']}")
    return {"reverted": previous["optiscaler"]["tag"]}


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
