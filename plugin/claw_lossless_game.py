"""小黄鸭 per game, from the pad (游戏配置 › 小黄鸭).

Lossless Scaling itself has one hotkey that starts / stops scaling. A game's own pad layout
(layouts/games/<exe>.json, the 手柄档位 page's 游戏配置档) gets one key or combo that sends exactly
that hotkey. data/lossless-pad.json remembers what we put in which layout, so a changed hotkey
(here, in 设置 › 小黄鸭 or in LS itself) is written into every game's layout again.

Installed additively from claw_agent.run(), after claw_upscale:
    import claw_lossless_game
    claw_lossless_game.hook(service_module, METHODS, logging)

Front-end:
    game_settings_get(item)["lossless"]   gains hotkey, padKey (label or None), padBinding
    lossless_pad(item, binding, force)    record a key / combo; binding None removes it
    lossless_hotkey(text)                 LS's own hotkey, e.g. "Ctrl+Alt+S" (LS has only one)
"""
import asyncio
import copy
import json
import ntpath
import os
from pathlib import Path
import re
import time

from claw_upscale import insert as pad

RECORD = "lossless-pad.json"
MODIFIERS = {"Control": "LCtrl", "Alt": "LAlt", "Shift": "LShift", "Windows": "LWin"}
NAMES = {"Escape": "Esc", "Return": "Enter", "Back": "Backspace", "OemPlus": "Equals", "OemMinus": "Minus",
         "OemComma": "Comma", "OemPeriod": "Period", "OemQuestion": "Slash", "OemSemicolon": "Semicolon",
         "OemQuotes": "Quote", "OemOpenBrackets": "LeftBracket", "OemCloseBrackets": "RightBracket",
         "OemPipe": "Backslash", "OemTilde": "Grave", "Add": "NumAdd", "Subtract": "NumSubtract",
         "Multiply": "NumMultiply", "Divide": "NumDivide", "Decimal": "NumDecimal"}
# Keys that may be LS's hotkey without Ctrl / Alt / Shift / Win: a global hotkey on a bare letter,
# digit, arrow or Space would take that key away from every program.
ALONE = re.compile(r"F([1-9]|1\d|2[0-4])|Insert|Delete|Home|End|PageUp|PageDown|NumPad[0-9]|Add|Subtract|Multiply|Divide|Decimal")


# ---- pure helpers ------------------------------------------------------------------------------

def layout_keys(parsed):
    """(key, modifiers) from claw_lossless.parse_hotkey -> the input layer's key names."""
    key, modifiers = parsed
    if key.startswith("NumPad"):
        key = "Num" + key[-1]
    elif re.fullmatch(r"D[0-9]", key):
        key = key[1]
    held = [MODIFIERS[m] for m in ("Control", "Alt", "Shift", "Windows") if m in modifiers.split()]
    return held + [NAMES.get(key, key)]


def is_ours(item, keys):
    cmd = (item or {}).get("command") or {}
    return cmd.get("type") == "keyboard" and cmd.get("keys") == keys


def find(layout, keys):
    for source, items in ((layout or {}).get("buttons") or {}).items():
        for item in items:
            if is_ours(item, keys):
                return {"source": source, "chordWith": item.get("chordWith") if item.get("trigger") == "chord" else None}
    return None


def strip(layout, keys, added_pass=None):
    """Layout without our binding (and without the pass-through we added for a combo)."""
    out = copy.deepcopy(layout)
    buttons = out.setdefault("buttons", {})
    for source in list(buttons):
        before = buttons[source]
        items = [i for i in before if not is_ours(i, keys)]
        if source == added_pass and items and all(pad._is_pass(i, source) for i in items):
            items = []
        if items:
            buttons[source] = items
        elif before:
            del buttons[source]
    return out


def conflict(layout, binding):
    """What the key already does (text), or None. A single press and a combo on one key live side by side."""
    source, chord = binding["source"], binding["chordWith"]
    items = ((layout or {}).get("buttons") or {}).get(source, [])
    if chord:
        for i in items:
            if i.get("trigger") == "chord" and i.get("chordWith") == chord:
                return pad.command_label(i.get("command"), source) or None
        return None
    used = [i for i in items if i.get("trigger") != "chord" and (i.get("command") or {}).get("type") != "none"
            and not pad._is_pass(i, source)]
    if used:
        return pad.command_label(used[0].get("command"), source) or None
    return "手柄 " + pad.name(source) if source in pad.PAD_LIKE else None


def bind(layout, binding, keys):
    """-> (layout, added_pass)"""
    out = copy.deepcopy(layout)
    buttons = out.setdefault("buttons", {})
    source, chord = binding["source"], binding["chordWith"]
    command = {"type": "keyboard", "keys": list(keys)}
    items = buttons.get(source)
    if not chord:
        combos = [i for i in items or [] if i.get("trigger") == "chord"]
        buttons[source] = [pad._activator("regular", command)] + combos
        return out, None
    added = None
    if items is None:
        # a bound source no longer passes through by itself: keep the plain press for the game
        items = [pad._activator("regular", {"type": "gamepad", "button": source})] if source in pad.PAD_LIKE else []
        added = source if items else None
    items = [i for i in items if not (i.get("trigger") == "chord" and i.get("chordWith") == chord)]
    buttons[source] = items + [pad._activator("chord", command, chord)]
    return out, added


# ---- record ------------------------------------------------------------------------------------

def _read(service):
    try:
        value = json.loads((Path(service._data) / RECORD).read_text(encoding="utf-8"))
        return value if isinstance(value, dict) else {}
    except (OSError, ValueError):
        return {}


def _write(service, value):
    path = Path(service._data) / RECORD
    temp = path.with_suffix(".tmp")
    temp.write_text(json.dumps(value, ensure_ascii=False, indent=1), encoding="utf-8")
    os.replace(temp, path)


def _lock(service):
    if not hasattr(service, "_lossless_pad_lock"):
        service._lossless_pad_lock = asyncio.Lock()
    return service._lossless_pad_lock


def _game(item):
    exe = item.get("exe") if isinstance(item, dict) else None
    if not isinstance(exe, str) or not exe.lower().endswith(".exe"):
        raise ValueError("找不到这款游戏的程序")
    return ntpath.basename(exe)


def _hotkey(service, module):
    """LS's hotkey as text and as layout keys, read from its settings file."""
    _, root, _ = service._lossless_editor._load()
    text = module._lossless_module.hotkey_text(root)
    return text, layout_keys(module._lossless_module.parse_hotkey(text))


def _default(layer):
    return type(layer).__init__.__globals__["default_layout"]()


def _same(a, b):
    keep = lambda x: {k: v for k, v in (x or {}).items() if k != "name"}
    return keep(a) == keep(b)


async def sync(service, module):
    """Put LS's current hotkey into every game layout that still carries an older one."""
    async with _lock(service):
        record = await asyncio.to_thread(_read, service)
        if not record:
            return
        _, keys = await asyncio.to_thread(_hotkey, service, module)
        layer, changed = service._input, False
        for name, mark in list(record.items()):
            if mark.get("keys") == keys:
                continue
            changed = True
            own = await asyncio.to_thread(layer.layouts.get, mark["exe"])
            found = find(own, mark.get("keys"))
            if not found:
                del record[name]         # taken out on the 手柄 page: not ours any more
                continue
            layout, _ = bind(strip(own, mark["keys"]), found, keys)
            await layer.save_layout(layout, mark["exe"])
            mark["keys"] = keys
        if changed:
            await asyncio.to_thread(_write, service, record)


async def pad_state(service, module, exe):
    text, keys = await asyncio.to_thread(_hotkey, service, module)
    found = None
    if exe:
        found = find(await asyncio.to_thread(service._input.layouts.get, ntpath.basename(exe)), keys)
    return {"hotkey": text, "padBinding": found, "padKey": pad.label(found)}


async def pad_set(service, module, item, binding, force):
    game, layer = _game(item), service._input
    binding = pad.validate(binding)
    await sync(service, module)
    async with _lock(service):
        _, keys = await asyncio.to_thread(_hotkey, service, module)
        record = await asyncio.to_thread(_read, service)
        mark = record.get(game.lower()) or {}
        own = await asyncio.to_thread(layer.layouts.get, game)
        base = own or await asyncio.to_thread(layer.layouts.get) or _default(layer)
        clean = strip(base, keys, mark.get("added"))
        what = None if force else conflict(clean, binding)
        if what:
            return {"conflict": what, "key": pad.label(binding)}
        layout, added = bind(clean, binding, keys)
        await layer.save_layout(layout, game)
        record[game.lower()] = {"exe": game, "keys": keys, "added": added, "created": own is None or bool(mark.get("created"))}
        await asyncio.to_thread(_write, service, record)
    return await pad_state(service, module, item["exe"])


async def pad_clear(service, module, item):
    game, layer = _game(item), service._input
    await sync(service, module)
    async with _lock(service):
        _, keys = await asyncio.to_thread(_hotkey, service, module)
        record = await asyncio.to_thread(_read, service)
        mark = record.pop(game.lower(), None) or {}
        own = await asyncio.to_thread(layer.layouts.get, game)
        if own is not None and find(own, keys):
            clean = strip(own, keys, mark.get("added"))
            if mark.get("created") and _same(clean, await asyncio.to_thread(layer.layouts.get) or _default(layer)):
                clean = None             # nothing of the user's own in it: the game uses 全局 again
            await layer.save_layout(clean, game)
        await asyncio.to_thread(_write, service, record)
    return await pad_state(service, module, item["exe"])


async def hotkey_set(service, module, text):
    key, modifiers = module._lossless_module.parse_hotkey(text)
    if modifiers == "None" and not ALONE.fullmatch(key):
        raise ValueError("这个键要配 Ctrl、Alt、Shift 或 Win")
    async with service._lossless_lock:
        for attempt in range(3):
            editor = await asyncio.to_thread(service._lossless_editor.read)
            if module._lossless_module.parse_hotkey(editor["globalValues"]["Hotkey"]) == (key, modifiers):
                break
            try:
                result = await service._save_lossless_settings(
                    {"revision": editor["revision"], "globalValues": {"Hotkey": text}, "profiles": [], "remove": []})
            except ValueError as error:      # LS rewrote its file in between
                if "已在别处修改" not in str(error) or attempt == 2:
                    raise
                await asyncio.sleep(.05)
                continue
            if result.get("warning"):
                raise RuntimeError(result["warning"])
            break
    await sync(service, module)
    return {"hotkey": (await asyncio.to_thread(_hotkey, service, module))[0]}


# ---- LS rewrites Settings.xml while it starts: don't read half a file, don't kill it half way ---

SETTLE = 2.0


async def settle(service):
    """Before LS is stopped again: it has been up for SETTLE seconds and is not writing its file."""
    until = time.monotonic() + 5
    while time.monotonic() < until:
        try:
            quiet = time.time() - service._lossless_editor.path.stat().st_mtime
        except OSError:
            quiet = SETTLE
        if time.monotonic() - getattr(service, "_lossless_saved", -SETTLE) >= SETTLE and not 0 <= quiet < .5:
            return
        await asyncio.sleep(.1)


def patient(load):
    def _load(self):
        for attempt in range(20):
            try:
                return load(self)
            except (ValueError, PermissionError) as error:
                if attempt == 19 or isinstance(error, ValueError) and "无法读取" not in str(error):
                    raise
                time.sleep(.1)
    return _load


# ---- launch: LS has to be running for its hotkey (and its own auto scaling) to work -------------

def _wants_app(controller, path):
    try:
        marks = json.loads((controller.data / RECORD).read_text(encoding="utf-8"))
    except (OSError, ValueError):
        marks = {}
    if ntpath.basename(path).lower() in marks:
        return True
    same = lambda a: ntpath.normcase(ntpath.normpath(a)) == ntpath.normcase(ntpath.normpath(path))
    return any(p["path"] and same(p["path"]) and p["values"].get("AutoScale") for p in controller.editor.read()["profiles"])


async def _ensure_app(controller, path):
    exe = await asyncio.to_thread(controller.config.exe)
    if not exe or await asyncio.to_thread(controller.config.pids, exe):
        return
    if not await asyncio.to_thread(_wants_app, controller, path):
        return
    await asyncio.to_thread(controller.start_app, exe)
    for _ in range(30):
        if await asyncio.to_thread(controller.config.pids, exe):
            return
        await asyncio.sleep(.1)


def hook(service_module, methods, logging):
    """Never raises."""
    try:
        Service = service_module.Service
        Controller = service_module._lossless_module.LaunchController
        get_original = Service.game_settings_get
        save_original = Service._save_lossless_settings
        launch_original = Controller.launch

        Editor = service_module._lossless_module.SettingsEditor
        Editor._load = patient(Editor._load)

        async def game_settings_get(self, item):
            result = await get_original(self, item)
            ls = result.get("lossless") or {}
            if ls.get("configured"):
                try:
                    await sync(self, service_module)
                    ls.update(await pad_state(self, service_module, result.get("exe")))
                except Exception as error:
                    logging.info("lossless pad: state %s", error)
            return result

        async def _save_lossless_settings(self, value, start_if_stopped=False):
            await settle(self)
            result = await save_original(self, value, start_if_stopped)
            self._lossless_saved = time.monotonic()
            if "Hotkey" in (value.get("globalValues") or {}):
                try:
                    await sync(self, service_module)
                except Exception:
                    logging.exception("lossless pad: layouts not updated")
            return result

        async def lossless_pad(self, item, binding=None, force=False):
            if binding is None:
                return await pad_clear(self, service_module, item)
            return await pad_set(self, service_module, item, binding, bool(force))

        async def lossless_hotkey(self, text):
            return await hotkey_set(self, service_module, text)

        async def launch(self, value):
            path = value.get("exe", "") if isinstance(value, dict) else ""
            if path:
                try:
                    await _ensure_app(self, path)
                except Exception:
                    logging.exception("lossless pad: app not started")
            return await launch_original(self, value)

        for fn in (game_settings_get, _save_lossless_settings, lossless_pad, lossless_hotkey):
            setattr(Service, fn.__name__, fn)
        Controller.launch = launch
        for name in ("lossless_pad", "lossless_hotkey"):
            methods.add(name) if isinstance(methods, set) else methods.update({name: None})
        logging.info("lossless pad: installed")
    except Exception:
        logging.exception("lossless pad: not installed")
