"""Agent integration: front-end methods + launch hook + watcher.

Installed additively from claw_agent.run():
    from claw_upscale import agent as upscale_agent
    upscale_agent.hook(service_module, METHODS, logging)

Front-end calls (all return plain JSON):
    upscale_state(game)            one game's detection, plan, options and current choice
    upscale_set(game, changes)     enabled / upscaler / fg / ratio / riskOk; applies or rolls back at once
    upscale_tags()                 {key: [tech tags]} for cards, from the cached scan
`game` is a key ("steam-2407270"), a Steam appid, or {"appId": ..} / {"exe": ..}.
"""
import asyncio
import json
import logging
import os
import threading

from . import core, install, insert as insert_mod, plan as plan_mod
from . import launch_cancel

_lock = core.LOCK                 # one apply / rollback / upgrade at a time (shared with the watcher)
SCREEN = (1920, 1200)             # Claw 8 EX panel; render sizes keep 16:10
RATIOS = [None, 1.5, 1.7, 2.0, 1.0]
UPSCALER_LABEL = {"xess": "XeSS", "fsr4": "FSR4", "native": "原生"}


def _key(game):
    if isinstance(game, dict):
        if str(game.get("key") or "").strip():
            return str(game["key"])
        appid = str(game.get("appId") or game.get("appid") or "")
        if appid.isdigit():
            return "steam-" + appid
        exe = os.path.normcase(os.path.normpath(str(game.get("exe") or "")))
        if exe:
            for key, entry in core.load_scan().items():
                for folder in (entry.get("exe_dir"), entry.get("root")):
                    if folder and exe.startswith(os.path.normcase(os.path.normpath(folder)) + os.sep):
                        return key
        raise ValueError("找不到这个游戏")
    text = str(game or "").strip()
    if text.isdigit():
        return "steam-" + text
    if not text:
        raise ValueError("找不到这个游戏")
    return text


def _prefs(key):
    return core.settings().get("games", {}).get(key, {})


def _save_prefs(key, values):
    data = core._read("settings.json", {})
    games = data.setdefault("games", {})
    games[key] = {**games.get(key, {}), **values}
    core._write("settings.json", data)


def _render(ratio):
    if not ratio:
        return None
    return [round(SCREEN[0] / ratio), round(SCREEN[1] / ratio)]


def tags_of(entry):
    tags = []
    for feat in entry.get("features") or []:
        name = {"DLSSG": "DLSS FG", "FSRFG": "FSR FG", "XeFG": "XeFG", "FSR3.1": "FSR3"}.get(feat, feat)
        if feat in ("DLSSD", "Streamline", "XeLL", "DLSS1", "Reflex"):
            continue
        if name not in tags:
            tags.append(name)
    return tags


def state(game):
    key = _key(game)
    entry = core.scan(only=key).get(key)
    if not entry:
        raise ValueError("找不到这个游戏")
    prefs = _prefs(key)
    upscaler = prefs.get("profile") or "xess"
    fg = prefs.get("fg") or "off"
    ratio = prefs.get("ratio")
    base = core.make_plan(key, scan_entry=entry, profile="xess", fg="off")
    inst = install.check(key)
    status = base["status"]
    # options the UI may show
    upscalers = []
    if status == "native":
        upscalers.append("native")
    if status in ("ready", "native"):
        upscalers += ["xess", "fsr4"]
    fg_options = ["off"]
    if status == "ready":
        fg_plan = core.make_plan(key, scan_entry=entry, profile="xess", fg="xefg")
        if fg_plan.get("fg", "off") != "off" and fg_plan["fg"] != "native-xefg" and not fg_plan.get("experimental"):
            fg_options.append("xefg")
    if status == "native" and not prefs.get("enabled"):
        upscaler = "native"
    v = core.verdicts().get(key, {})
    rt = core.runtime_records().get(key, {})
    injectable = status in ("ready", "native")
    return {
        # the panel (游戏配置 › OptiScaler): can it go in, is it in, did the last real run use it
        "injectable": injectable, "reason": None if injectable else _short_reason(status, base.get("reasons", []), entry),
        "injected": inst["installed"], "run": _run_result(v, base, inst["installed"]),
        "padExe": os.path.basename(entry.get("exe") or "") or None,
        "key": key, "name": entry.get("name"), "appid": entry.get("appid"),
        "status": status,                       # ready | native | needs_mod | unsupported | blocked
        "reasons": base.get("reasons", []), "risk": base.get("risk", []),
        "tags": tags_of(entry), "api": base.get("api", []), "input": base.get("input"),
        "engine": entry.get("engine", []),
        "enabled": bool(prefs.get("enabled")) and inst["installed"],
        "installed": inst["installed"], "problems": inst.get("problems", []),
        "riskOk": bool(prefs.get("riskOk")),
        "upscaler": upscaler, "fg": fg if fg in fg_options else "off", "ratio": ratio,
        "options": {"upscaler": upscalers, "fg": fg_options,
                    "ratio": [{"value": r, "render": _render(r)} for r in RATIOS]},
        "verdict": v.get("verdict"), "verdictWhy": v.get("why"),
        "upscalerActive": v.get("upscalers") or rt.get("upscalers"), "fgActive": rt.get("fg_active"),
        "launch": base.get("launch"),
    }


def _short_reason(status, reasons, entry):
    """One short line for 「原因」 (the plan's reasons are for logs)."""
    text = " ".join(reasons or [])
    if status == "unsupported":
        return "只有 DLSS 1" if "DLSS 1" in text else "游戏没有超分接口"
    if status == "needs_mod":
        return "需要先装 mod"
    for needle, short in (("32 位", "32 位程序"), ("找不到游戏主程序", "找不到主程序"),
                          ("别人装的 OptiScaler", "已有别的 OptiScaler"), ("兼容表标注不可用", "兼容表标注不可用"),
                          ("代理名都被", "代理 DLL 名被占用"), ("上次验证失败", "注入后游戏崩溃过")):
        if needle in text:
            return short
    return reasons[0][:24] if reasons else "不支持"


def _run_result(v, base, injected):
    """Only after a real run with OptiScaler in place (the watcher writes `session` on exit)."""
    if not injected or not v.get("session"):
        return None
    if v.get("verdict") == "verified":
        return {"ok": True, "why": None}
    session = v.get("session") or {}
    if session.get("log_verdict") == "not_loaded" or (session.get("proxy_loaded") is False):
        return {"ok": False, "why": "OptiScaler 没被游戏加载"}
    tech = {"DLSS": "DLSS", "XeSS": "XeSS"}.get(base.get("input"), "FSR" if str(base.get("input") or "").startswith("FSR") else "超分")
    return {"ok": False, "why": "游戏内没开 " + tech}


def set_values(game, changes):
    if not isinstance(changes, dict):
        raise ValueError("参数格式错误")
    key = _key(game)
    allowed = {"enabled", "upscaler", "fg", "ratio", "riskOk"}
    if set(changes) - allowed:
        raise ValueError("不支持的设置")
    cur = state(key)
    upscaler = changes.get("upscaler", cur["upscaler"])
    fg = changes.get("fg", cur["fg"])
    ratio = changes.get("ratio", cur["ratio"])
    enabled = changes.get("enabled", cur["enabled"])
    if upscaler not in ("xess", "fsr4", "native") or fg not in ("off", "xefg") or \
            (ratio is not None and ratio not in RATIOS) or type(enabled) is not bool:
        raise ValueError("设置值无效")
    if "riskOk" in changes:
        _save_prefs(key, {"riskOk": bool(changes["riskOk"])})
    if upscaler == "native":
        enabled = False                         # native XeSS: OptiScaler stays out
    if enabled:
        if cur["status"] not in ("ready", "native"):
            raise ValueError("这个游戏用不了")
        if cur["risk"] and not (changes.get("riskOk") or cur["riskOk"]):
            return {**cur, "needsConfirm": cur["risk"]}
        if _running(cur):
            raise RuntimeError("游戏正在运行，退出后再切换")
    with _lock:
        if enabled:
            prefs = {"enabled": True, "profile": upscaler, "fg": fg, "ratio": ratio}
            _save_prefs(key, prefs)
            try:
                core.apply(key, profile=upscaler, fg=fg, ratio=ratio, force=cur["status"] == "native")
            except Exception:
                _save_prefs(key, {"enabled": False})
                raise
        else:
            _save_prefs(key, {"enabled": False, "profile": None if upscaler == "native" else upscaler,
                              "fg": fg, "ratio": ratio})
            if install.check(key)["installed"]:
                if _running(cur):
                    raise RuntimeError("游戏正在运行，退出后再关闭")
                res = core.rollback(key)
                if not res.get("rolled_back"):
                    raise RuntimeError("还原没有完成")
    return state(key)


def _running(st):
    entry = core.load_scan().get(st["key"]) or {}
    exe = os.path.basename(entry.get("exe") or "").lower()
    if not exe:
        return False
    from . import runtime
    return any(name == exe for _, name in runtime.processes())


def tags():
    return {k: tags_of(v) for k, v in core.load_scan().items() if tags_of(v)}


def on_launch(value):
    """Before a game starts: re-check / repair our files for an enabled game."""
    try:
        key = _key(value)
    except ValueError:
        return None
    prefs = _prefs(key)
    if not prefs.get("enabled"):
        return None
    with _lock:
        if not install.check(key)["installed"]:
            # rolled back after a crash, or removed by a game update / verify
            if core.verdicts().get(key, {}).get("verdict") == "incompatible":
                return {"key": key, "skipped": "incompatible"}
            core.apply(key, profile=prefs.get("profile") or "xess", fg=prefs.get("fg") or "off",
                       ratio=prefs.get("ratio"), force=True)
            return {"key": key, "applied": True}
        res = {"key": key, **core.pre_launch(key)}
    # a newer stable release may be out: fetch it in the background, swap it in for games that aren't running
    threading.Thread(target=refresh_and_upgrade, args=(key,), name="upscale-update", daemon=True).start()
    return res


def take_notice(game):
    """Once, at the next launch after an automatic upgrade: the library shows it as a toast."""
    try:
        key = _key(game)
    except ValueError:
        return None
    data = core._read("settings.json", {})
    tag = data.get("games", {}).get(key, {}).pop("upgradeNotice", None)
    if tag:
        core._write("settings.json", data)
        return "OptiScaler 已更新到 " + tag.lstrip("v")
    return None


def upgrade_idle(skip=(), log=None):
    """Swap cached newer releases into every injected game that is not running now."""
    from . import runtime
    log = log or (lambda m: logging.info("upscale: %s", m))
    try:
        running = {exe for _, exe in runtime.processes()}
    except Exception:
        return
    base = core.data_root() / "installs"
    for m in sorted(base.glob("*/manifest.json")) if base.exists() else []:
        try:
            man = json.loads(m.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            continue
        key = man.get("key")
        if not key or key in skip or man.get("state") != "applied" or not _prefs(key).get("enabled"):
            continue
        if os.path.basename(man.get("exe", "")).lower() in running:
            continue
        try:
            with _lock:
                core.upgrade(key, log=log)
        except Exception as exc:
            log(f"upgrade {key} error: {exc!r}")


def refresh_and_upgrade(skip=None):
    try:
        from . import components
        components.ensure_all("stable")   # GitHub via the system proxy; cached 6 h; offline keeps the cache
    except Exception as exc:
        logging.info("upscale: release check failed: %r", exc)
    upgrade_idle(skip=(skip,) if skip else ())


# ---- Insert on the pad: this game's pad layout (手柄档位 › 游戏配置档) ----------------------------------

async def _with_insert(service, st):
    """Add the game's current Insert binding (read from its pad layout) to a state."""
    layer = getattr(service, "_input", None)
    exe = st.get("padExe")
    found = None
    if layer is not None and exe:
        try:
            found = insert_mod.find(await asyncio.to_thread(layer.layouts.get, exe))
        except ValueError:
            found = None
    st["insert"] = insert_mod.label(found)
    st["insertKey"] = found
    return st


def _layer_and_exe(service, key):
    layer = getattr(service, "_input", None)
    if layer is None:
        raise RuntimeError("后台没有手柄输入层")
    exe = os.path.basename((core.load_scan().get(key) or {}).get("exe") or "")
    if not exe:
        raise ValueError("找不到这款游戏的程序")
    return layer, exe


async def insert_set(service, game, binding, force=False):
    """Record a key / combo as Insert in this game's pad layout. A key that already does something
    returns {"conflict": text} unless force (the panel asks 是/否 first)."""
    key = _key(game)
    binding = insert_mod.validate(binding)
    layer, exe = _layer_and_exe(service, key)
    prefs = _prefs(key)
    own = await asyncio.to_thread(layer.layouts.get, exe)
    created = own is None
    base = own or await asyncio.to_thread(layer.layouts.get) or _input_default(layer)
    clean = insert_mod.strip(base, (prefs.get("insertPad") or {}).get("added"))
    if not force:
        what = insert_mod.conflict(clean, binding)
        if what:
            return {"conflict": what, "key": insert_mod.label(binding)}
    layout, added = insert_mod.bind(clean, binding)
    await layer.save_layout(layout, exe)
    _save_prefs(key, {"insertPad": {"exe": exe, "added": added,
                                    "created": bool(created or (prefs.get("insertPad") or {}).get("created"))}})
    return await _with_insert(service, await asyncio.to_thread(state, key))


async def insert_clear(service, key):
    """Take the Insert binding out again; a layout the injection created goes back to 全局."""
    try:
        layer, exe = _layer_and_exe(service, key)
    except (RuntimeError, ValueError):
        return
    mark = _prefs(key).get("insertPad") or {}
    own = await asyncio.to_thread(layer.layouts.get, exe)
    if own is not None:
        clean = insert_mod.strip(own, mark.get("added"))
        if mark.get("created"):
            glob = await asyncio.to_thread(layer.layouts.get) or _input_default(layer)
            if _same_layout(clean, insert_mod.strip(glob)):
                clean = None   # nothing of the user's own in it: the game uses 全局 again
        if clean is None or clean != own:
            await layer.save_layout(clean, exe)
    _save_prefs(key, {"insertPad": None})


def _same_layout(a, b):
    keep = lambda x: {k: v for k, v in (x or {}).items() if k != "name"}
    return keep(a) == keep(b)


def _input_default(layer):
    """The input layer's own empty layout (its module is loaded by file path, not in sys.modules)."""
    return type(layer).__init__.__globals__["default_layout"]()


# ---- recording M1 / M2: the firmware sends them as F22 / F23 while the panel listens ------------------

_RECORD_FILE = "record-backkeys.json"
_OWN_CODES = {"m1": [0x9D], "m2": [0x9C]}   # KEY_F22 / KEY_F23 in the pad's code table
_record_restore = None


async def record_back_keys(service, on):
    """on: M1 / M2 -> F22 / F23 (unless the input layer already holds them), originals kept on disk;
    off (or 30 s later): put the originals back."""
    global _record_restore
    pad = getattr(service, "_gamepad", None)
    if pad is None:
        return {"backKeys": False}
    if _record_restore and not _record_restore.done():
        _record_restore.cancel()
    saved = core._read(_RECORD_FILE, {})
    if not on:
        for back, codes in saved.items():
            try:
                await service.set_back_key(back, codes)
            except Exception:
                logging_.exception("upscale: back key %s not restored", back)
        if saved:
            core._write(_RECORD_FILE, {})
        return {"backKeys": False}
    st = await pad.read()
    if not st.get("available"):
        return {"backKeys": False}
    taken = set((getattr(service, "_input", None) and service._input._firmware_record().get("items") or {}))
    for back in ("m1", "m2"):
        codes = (st.get("backKeys") or {}).get(back, {}).get("codes") or []
        if back in taken or codes == _OWN_CODES[back] or back in saved:
            continue
        saved[back] = codes
        core._write(_RECORD_FILE, saved)
        await service.set_back_key(back, _OWN_CODES[back])

    async def later():
        await asyncio.sleep(30)
        await record_back_keys(service, False)
    _record_restore = asyncio.ensure_future(later())
    return {"backKeys": True}


logging_ = None


def hook(service_module, methods, logging):
    """Add the front-end methods and the launch hook to the agent. Never raises."""
    global logging_
    logging_ = logging
    try:
        Service = service_module.Service

        async def upscale_state(self, game):
            if (_record_restore is None or _record_restore.done()) and core._read(_RECORD_FILE, {}):
                await record_back_keys(self, False)   # a recording the panel never ended (library closed)
            return await _with_insert(self, await asyncio.to_thread(state, game))

        async def upscale_set(self, game, changes):
            result = await asyncio.to_thread(set_values, game, changes)
            if isinstance(changes, dict) and changes.get("enabled") is False and not result.get("injected"):
                try:
                    await insert_clear(self, result["key"])
                except Exception:
                    logging.exception("upscale: insert binding not removed")
            return await _with_insert(self, result)

        async def upscale_tags(self):
            return await asyncio.to_thread(tags)

        async def upscale_insert(self, game, binding=None, force=False):
            if binding is None:
                await insert_clear(self, _key(game))
                return await _with_insert(self, await asyncio.to_thread(state, game))
            return await insert_set(self, game, binding, bool(force))

        async def upscale_record(self, on):
            return await record_back_keys(self, bool(on))

        async def upscale_notice(self, game):
            return await asyncio.to_thread(take_notice, game)

        async def launch_cancel_game(self, folder, since):
            # 游戏库启动画面上取消启动：结束这次刚起来的游戏进程（只认游戏目录里、这次启动之后创建的进程）
            found = await asyncio.to_thread(launch_cancel.targets, folder, since)
            killed = []
            for p in sorted(found, key=lambda q: q["created"]):
                if not await asyncio.to_thread(launch_cancel.still, p):
                    continue
                try:
                    await self._power._call("kill", pid=p["pid"])
                    killed.append({"pid": p["pid"], "name": p["name"]})
                except Exception as ex:
                    logging.warning("launch cancel: kill %s %s failed: %s", p["pid"], p["name"], ex)
            if killed:
                logging.info("launch cancel: %s", killed)
            return killed

        for fn in (upscale_state, upscale_set, upscale_tags, upscale_insert, upscale_record, upscale_notice, launch_cancel_game):
            setattr(Service, fn.__name__, fn)
            methods.add(fn.__name__) if isinstance(methods, set) else methods.update({fn.__name__: None})

        original = Service.note_game_launch

        async def note_game_launch(self, value):
            try:
                res = await asyncio.wait_for(asyncio.to_thread(on_launch, value), 20)
                if res:
                    logging.info("upscale: launch %s", res)
            except Exception:
                logging.exception("upscale: launch hook failed")
            return await original(self, value)

        Service.note_game_launch = note_game_launch

        def warm():
            try:
                core.scan()
                refresh_and_upgrade()
            except Exception:
                logging.exception("upscale: warm-up failed")
        threading.Thread(target=warm, name="upscale-warm", daemon=True).start()
        from . import runtime
        runtime.start_in_agent(logging)
        logging.info("upscale: installed")
    except Exception:
        logging.exception("upscale: not installed")
