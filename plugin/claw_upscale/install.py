"""Put a plan in place and take it back out exactly.

Every file we write into a game folder is listed in installs/<key>/manifest.json
with its sha256. A game file we would overwrite is first copied to
installs/<key>/backup/ (hash recorded). Rollback deletes what we placed (and the
logs OptiScaler wrote), restores the backups, re-hashes them and compares the
exe folder against the listing taken before the install."""
import json
import os
import re
import shutil
import time
from pathlib import Path

from . import data_root
from .components import sha256

MARKER = "claw-optiscaler.json"
SKIP_PACKAGE = re.compile(r"^(!!.*|setup_windows\.bat|setup_linux\.sh|licenses/.*|.*streamlined_fetcher.*\.bat|"
                          r"fakenvapi\.(dll|ini)|dlssg_to_fsr3_amd_is_better\.dll|optiscaler/dlssg_to_fsr3_amd_is_better\.dll)$",
                          re.I)
RUNTIME_ARTIFACTS = re.compile(r"(optiscaler.*\.log|fakenvapi.*\.log|optiscaler\.ini\.bak|.*_optiscaler.*\.log)$", re.I)


def install_dir(key):
    return data_root() / "installs" / re.sub(r"[^\w.\-]", "_", key)


def load_manifest(key):
    try:
        return json.loads((install_dir(key) / "manifest.json").read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None


def _save_manifest(key, manifest):
    d = install_dir(key)
    d.mkdir(parents=True, exist_ok=True)
    tmp = d / "manifest.tmp"
    tmp.write_text(json.dumps(manifest, indent=1, ensure_ascii=False), encoding="utf-8")
    os.replace(tmp, d / "manifest.json")


def placed_paths():
    """Absolute paths of every file we currently have placed in any game."""
    out = []
    base = data_root() / "installs"
    for m in base.glob("*/manifest.json") if base.exists() else []:
        try:
            man = json.loads(m.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            continue
        out += [os.path.join(man["exe_dir"], p["rel"]) for p in man.get("placed", [])]
    return out


def listing(folder, recursive=False, hashes=False):
    """{relative path: [size, mtime_ns or sha256]} of a folder (top level unless
    recursive). Size + mtime is enough to see a change; hashes=True for proofs."""
    folder = Path(folder)
    out = {}
    it = folder.rglob("*") if recursive else folder.iterdir()
    for path in it:
        try:
            if path.is_file():
                st = path.stat()
                out[path.relative_to(folder).as_posix()] = [st.st_size, sha256(path) if hashes else st.st_mtime_ns]
        except OSError:
            pass
    return out


# ---------------------------------------------------------------- ini

def ini_sections(text):
    """{key_lower: [section, ...]} for a template, to place compat-list overrides."""
    where, section = {}, None
    for line in text.splitlines():
        s = line.strip()
        if s.startswith("[") and s.endswith("]"):
            section = s[1:-1]
        elif section and "=" in s and not s.startswith(";"):
            where.setdefault(s.split("=", 1)[0].strip().lower(), []).append(section)
    return where


def set_ini(text, values):
    """Set {section: {key: value}} in an ini text, keeping comments and order."""
    lines = text.splitlines()
    todo = {sec.lower(): {k.lower(): (k, v) for k, v in kv.items()} for sec, kv in values.items()}
    section, out, last_in = None, [], {}
    for line in lines:
        s = line.strip()
        if s.startswith("[") and s.endswith("]"):
            section = s[1:-1].lower()
            out.append(line)
            last_in[section] = len(out)
            continue
        if section in todo and "=" in s and not s.startswith(";"):
            key = s.split("=", 1)[0].strip()
            if key.lower() in todo[section]:
                name, value = todo[section].pop(key.lower())
                out.append(f"{key}={value}")
                last_in[section] = len(out)
                continue
        out.append(line)
        if section is not None and s and not s.startswith(";"):
            last_in[section] = len(out)
    # keys the template did not have: append under their section (or a new one)
    for sec, rest in todo.items():
        if not rest:
            continue
        new = [f"{name}={value}" for name, value in rest.values()]
        if sec in last_in:
            at = last_in[sec]
            out[at:at] = new
            for other in last_in:
                if last_in[other] >= at and other != sec:
                    last_in[other] += len(new)
        else:
            out += ["", f"[{next(k for k in values if k.lower() == sec)}]"] + new
    return "\n".join(out) + "\n"


def build_ini(template, plan):
    values = {sec: dict(kv) for sec, kv in plan.get("ini", {}).items()}
    where = ini_sections(template)
    for key, value in (plan.get("compat_ini") or {}).items():
        secs = where.get(key.lower(), [])
        if len(secs) == 1:  # ambiguous keys like "Enabled" are skipped
            values.setdefault(secs[0], {})[key] = value
    return set_ini(template, values)


# ---------------------------------------------------------------- files

def package_files(plan, comps):
    """[(relative destination, source path)] for the plan."""
    opti = Path(comps["optiscaler"]["dir"])
    files = []
    for rel in comps["optiscaler"]["files"]:
        low = rel.lower()
        if SKIP_PACKAGE.match(low) or low in ("optiscaler.dll", "optiscaler.ini"):
            continue
        files.append((rel, opti / rel))
    files.append((plan["proxy"], opti / "OptiScaler.dll"))
    if plan.get("fakenvapi"):
        fk = comps.get("fakenvapi")
        src = Path(fk["dir"]) if fk else opti
        for name in ("fakenvapi.dll", "fakenvapi.ini"):
            if (src / name).exists():
                files.append((name, src / name))
    if plan.get("optipatcher") and comps.get("optipatcher"):
        op = comps["optipatcher"]
        asi = next(iter(op["files"]))
        files.append(("OptiScaler/plugins/OptiPatcher.asi", Path(op["dir"]) / asi))
    return files


def _copy(src, dest):
    dest.parent.mkdir(parents=True, exist_ok=True)
    tmp = dest.with_name(dest.name + ".claw-tmp")
    shutil.copyfile(src, tmp)
    os.replace(tmp, dest)


def apply(plan, comps, scan_entry=None):
    if plan["status"] != "ready":
        raise RuntimeError(f"{plan['name']}: 方案状态是 {plan['status']}, 不安装 ({'; '.join(plan['reasons'])})")
    key, exe_dir = plan["key"], Path(plan["exe_dir"])
    old = load_manifest(key)
    want = {"launch": plan.get("launch"), "channel": plan["channel"], "version": comps["optiscaler"]["tag"], "proxy": plan["proxy"],
            "ini": plan.get("ini"), "compat_ini": plan.get("compat_ini"), "fakenvapi": plan.get("fakenvapi"),
            "optipatcher": plan.get("optipatcher")}
    if old and old.get("state") == "applied":
        if old.get("want") == want and not check(key)["problems"]:
            return {"changed": False, "manifest": old}
        rollback(key)

    template = (Path(comps["optiscaler"]["dir"]) / "OptiScaler.ini").read_text(encoding="utf-8", errors="replace")
    ini_text = build_ini(template, plan)
    work = install_dir(key)
    shutil.rmtree(work / "backup", ignore_errors=True)
    (work / "backup").mkdir(parents=True, exist_ok=True)
    ini_src = work / "OptiScaler.ini"
    ini_src.write_text(ini_text, encoding="utf-8")
    marker_src = work / MARKER
    marker_src.write_text(json.dumps({"by": "Claw Toolbox", "key": key, "version": want["version"],
                                      "at": int(time.time())}, ensure_ascii=False), encoding="utf-8")

    files = package_files(plan, comps) + [("OptiScaler.ini", ini_src), (MARKER, marker_src)]
    launch = plan.get("launch") or {}
    if launch.get("steam_appid"):
        appid_src = work / "steam_appid.txt"
        appid_src.write_text(str(launch["steam_appid"]), encoding="ascii")
        files.append(("steam_appid.txt", appid_src))
    created_dirs = []
    for rel, _ in files:
        parent = Path(rel).parent
        while str(parent) not in (".", ""):
            if not (exe_dir / parent).exists() and parent.as_posix() not in created_dirs:
                created_dirs.append(parent.as_posix())
            parent = parent.parent
    created_dirs.sort(key=lambda p: p.count("/"))

    manifest = {"key": key, "name": plan["name"], "exe": plan["exe"], "exe_dir": str(exe_dir), "want": want,
                "state": "applying", "applied_at": int(time.time()), "plan": plan,
                "before": listing(exe_dir), "created_dirs": created_dirs, "placed": []}
    _save_manifest(key, manifest)
    try:
        for rel, src in files:
            dest = exe_dir / rel
            item = {"rel": rel, "sha256": sha256(src), "size": os.path.getsize(src), "backup": None}
            if dest.exists():
                backup = work / "backup" / rel
                backup.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(dest, backup)
                item["backup"] = rel
                item["backup_sha256"] = sha256(backup)
            manifest["placed"].append(item)
            _save_manifest(key, manifest)  # record before touching, so a crash can be undone
            _copy(src, dest)
    except Exception:
        rollback(key)
        raise
    manifest["state"] = "applied"
    manifest["exe_stamp"] = (scan_entry or {}).get("exe_stamp")
    _save_manifest(key, manifest)
    return {"changed": True, "manifest": manifest}


def check(key):
    """Pre-launch check: is everything we placed still there and unchanged?"""
    man = load_manifest(key)
    if not man or man.get("state") != "applied":
        return {"installed": False, "problems": []}
    exe_dir, problems = Path(man["exe_dir"]), []
    for item in man["placed"]:
        dest = exe_dir / item["rel"]
        if not dest.exists():
            problems.append({"rel": item["rel"], "problem": "missing"})
        elif item["rel"].lower() != "optiscaler.ini" and sha256(dest) != item["sha256"]:
            problems.append({"rel": item["rel"], "problem": "changed"})
    return {"installed": True, "problems": problems, "manifest": man}


def repair(key):
    """After a game update replaced or removed some of our files: take the new
    game file as the new original (backup) and put ours back."""
    res = check(key)
    if not res["installed"] or not res["problems"]:
        return res
    man, work = res["manifest"], install_dir(key)
    exe_dir = Path(man["exe_dir"])
    for prob in res["problems"]:
        item = next(i for i in man["placed"] if i["rel"] == prob["rel"])
        dest = exe_dir / item["rel"]
        if prob["problem"] == "changed":
            backup = work / "backup" / item["rel"]
            backup.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(dest, backup)
            item["backup"], item["backup_sha256"] = item["rel"], sha256(backup)
        src = _source_for(man, item)
        if src is None:
            raise RuntimeError(f"缓存里找不到 {item['rel']} 的来源, 请重新 apply")
        _copy(src, dest)
    man["repaired_at"] = int(time.time())
    _save_manifest(key, man)
    return {**check(key), "repaired": [p["rel"] for p in res["problems"]]}


def _source_for(man, item):
    from .components import load_registry
    work = install_dir(man["key"])
    for candidate in (work / item["rel"], work / Path(item["rel"]).name):
        if candidate.exists() and sha256(candidate) == item["sha256"]:
            return candidate
    for comp in load_registry().values():
        for rel, digest in comp.get("files", {}).items():
            if digest == item["sha256"]:
                return Path(comp["dir"]) / rel
    return None


def _unlink_retry(path, seconds=15):
    """A game that was just closed keeps its DLLs locked for a few seconds."""
    deadline = time.monotonic() + seconds
    while True:
        try:
            path.unlink()
            return
        except PermissionError:
            if time.monotonic() > deadline:
                raise
            time.sleep(0.5)


def rollback(key):
    man = load_manifest(key)
    if not man:
        return {"rolled_back": False, "reason": "没有安装记录"}
    exe_dir, work = Path(man["exe_dir"]), install_dir(key)
    removed, restored, errors = [], [], []
    for item in reversed(man.get("placed", [])):
        dest = exe_dir / item["rel"]
        try:
            if dest.exists():
                _unlink_retry(dest)
                removed.append(item["rel"])
            if item.get("backup"):
                backup = work / "backup" / item["backup"]
                dest.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(backup, dest)
                if sha256(dest) != item["backup_sha256"]:
                    errors.append(f"{item['rel']}: 还原后校验不一致")
                restored.append(item["rel"])
        except OSError as exc:
            errors.append(f"{item['rel']}: {exc}")
    before = man.get("before", {})
    # Logs OptiScaler / fakenvapi wrote next to the game at run time.
    try:
        for entry in os.scandir(exe_dir):
            if entry.is_file() and entry.name not in before and RUNTIME_ARTIFACTS.match(entry.name):
                os.unlink(entry.path)
                removed.append(entry.name)
    except OSError as exc:
        errors.append(str(exc))
    for rel in sorted(man.get("created_dirs", []), key=lambda p: -p.count("/")):
        path = exe_dir / rel
        if path.exists():
            shutil.rmtree(path, ignore_errors=True)
            removed.append(rel + "/")
    after = listing(exe_dir)
    diff = {"added": sorted(set(after) - set(before)), "missing": sorted(set(before) - set(after)),
            "changed": sorted(k for k in set(after) & set(before) if after[k][1] != before[k][1])}
    clean = not any(diff.values()) and not errors
    man["state"] = "rolled_back" if clean else "rollback_incomplete"
    man["rolled_back_at"] = int(time.time())
    man["rollback"] = {"removed": removed, "restored": restored, "errors": errors, "diff": diff}
    _save_manifest(key, man)
    return {"rolled_back": True, "clean": clean, **man["rollback"]}


def set_log_level(key, level):
    """Change LogLevel in the installed OptiScaler.ini (after verification the
    per-frame warnings are not worth the disk writes)."""
    man = load_manifest(key)
    if not man or man.get("state") != "applied":
        return False
    path = Path(man["exe_dir"]) / "OptiScaler.ini"
    try:
        text = path.read_text(encoding="utf-8", errors="replace")
        path.write_text(set_ini(text, {"Log": {"LogLevel": str(level)}}), encoding="utf-8")
    except OSError:
        return False
    man["log_level"] = level
    _save_manifest(key, man)
    return True
