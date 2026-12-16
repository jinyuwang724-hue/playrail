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
import os
import threading

from . import core, install, plan as plan_mod

_lock = threading.Lock()          # one apply / rollback at a time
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
    return {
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
        return {"key": key, **core.pre_launch(key)}


def hook(service_module, methods, logging):
    """Add the front-end methods and the launch hook to the agent. Never raises."""
    try:
        Service = service_module.Service

        async def upscale_state(self, game):
            return await asyncio.to_thread(state, game)

        async def upscale_set(self, game, changes):
            return await asyncio.to_thread(set_values, game, changes)

        async def upscale_tags(self):
            return await asyncio.to_thread(tags)

        for fn in (upscale_state, upscale_set, upscale_tags):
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
                from . import components
                components.ensure_all("stable")
            except Exception:
                logging.exception("upscale: warm-up failed")
        threading.Thread(target=warm, name="upscale-warm", daemon=True).start()
        from . import runtime
        runtime.start_in_agent(logging)
        logging.info("upscale: installed")
    except Exception:
        logging.exception("upscale: not installed")
