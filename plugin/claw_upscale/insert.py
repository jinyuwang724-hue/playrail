"""OptiScaler's menu key (Insert) on the pad, stored in the game's own pad layout.

One feature, not two: the binding lives in the input layer's per-game layout
(layouts/games/<exe>.json, the 手柄档位 page's 游戏配置档), as a keyboard command "Insert".
A single key is a regular activator; a combo (View + LB) is a chord activator on the second key
with chordWith = the first. These helpers are pure (dict in, dict out) so they are testable
without the agent; agent.py does the reading and saving through the InputLayer.
"""
import copy

NAMES = {"Back": "View", "Start": "Menu", "Guide": "Xbox"}
SOURCES = ("A", "B", "X", "Y", "LB", "RB", "LT", "RT", "Back", "Start", "Guide", "LS", "RS",
           "Up", "Down", "Left", "Right", "M1", "M2")
PAD_LIKE = set(SOURCES) - {"M1", "M2"}   # sources that are a pad button of their own (pass through)
SYSTEM_LABEL = {"screenshot": "截图", "steamScreenshot": "截图", "keyboard": "屏幕键盘", "volumeUp": "音量 +",
                "volumeDown": "音量 -", "mute": "静音", "gamebar": "Game Bar", "library": "游戏库",
                "controlCenter": "控制中心", "steamMainMenu": "Steam 菜单"}


def name(source):
    return NAMES.get(source, source)


def label(binding):
    if not binding:
        return None
    if binding.get("chordWith"):
        return name(binding["chordWith"]) + " + " + name(binding["source"])
    return name(binding["source"])


def _activator(trigger, command, chord=None):
    item = {"trigger": trigger, "longPressMs": 300, "doublePressMs": 250, "startDelayMs": 0, "endDelayMs": 0,
            "repeatHz": 0, "toggle": False, "interruptible": True, "command": command}
    if chord:
        item["chordWith"] = chord
    return item


def is_insert(item):
    cmd = (item or {}).get("command") or {}
    return cmd.get("type") == "keyboard" and cmd.get("keys") == ["Insert"]


def _is_pass(item, source):
    cmd = (item or {}).get("command") or {}
    return item.get("trigger") == "regular" and cmd.get("type") == "gamepad" and cmd.get("button") == source


def command_label(cmd, source):
    kind = (cmd or {}).get("type")
    if kind == "keyboard":
        return " + ".join(cmd.get("keys") or [])
    if kind == "gamepad":
        return name(cmd.get("button") or "")
    if kind == "system":
        return SYSTEM_LABEL.get(cmd.get("action"), cmd.get("action") or "")
    if kind == "mouse":
        return "鼠标" + ("滚轮" if "wheel" in cmd else "")
    return ""


def find(layout):
    """The Insert binding in a layout, or None."""
    for source, items in ((layout or {}).get("buttons") or {}).items():
        for item in items:
            if is_insert(item):
                return {"source": source, "chordWith": item.get("chordWith") if item.get("trigger") == "chord" else None}
    return None


def validate(binding):
    if not isinstance(binding, dict) or binding.get("source") not in SOURCES:
        raise ValueError("按键无效")
    chord = binding.get("chordWith") or None
    if chord is not None and (chord not in SOURCES or chord == binding["source"]):
        raise ValueError("组合键无效")
    return {"source": binding["source"], "chordWith": chord}


def strip(layout, added_pass=None):
    """Layout without any Insert binding (and without the pass-through we added for a combo)."""
    out = copy.deepcopy(layout)
    buttons = out.setdefault("buttons", {})
    for source in list(buttons):
        items = [i for i in buttons[source] if not is_insert(i)]
        if added_pass and source == added_pass and items and all(_is_pass(i, source) for i in items):
            items = []
        if items:
            buttons[source] = items
        else:
            del buttons[source]
    return out


def conflict(layout, binding):
    """What the key already does in this layout (text for 「M2 已是截图」), or None."""
    buttons = (layout or {}).get("buttons") or {}
    source, chord = binding["source"], binding["chordWith"]
    items = [i for i in buttons.get(source, []) if not is_insert(i)]
    if chord:
        for i in items:
            if i.get("trigger") == "chord" and i.get("chordWith") == chord:
                return command_label(i.get("command"), source) or None
        return None
    used = [i for i in items if (i.get("command") or {}).get("type") != "none" and not _is_pass(i, source)]
    if used:
        return command_label(used[0].get("command"), source) or None
    if source in PAD_LIKE:
        return "手柄 " + name(source)   # a plain pad button: the game gets it today
    return None


def bind(layout, binding):
    """Layout with the Insert binding added (the key's own other mapping replaced). -> (layout, added_pass)."""
    out = copy.deepcopy(layout)
    buttons = out.setdefault("buttons", {})
    source, chord = binding["source"], binding["chordWith"]
    insert = {"type": "keyboard", "keys": ["Insert"]}
    if not chord:
        buttons[source] = [_activator("regular", insert)]
        return out, None
    added = None
    items = buttons.get(source)
    if items is None:
        # a bound source no longer passes through by itself: keep the plain press for the game
        items = [_activator("regular", {"type": "gamepad", "button": source})] if source in PAD_LIKE else []
        added = source if items else None
    items = [i for i in items if not (i.get("trigger") == "chord" and i.get("chordWith") == chord)]
    items.append(_activator("chord", insert, chord))
    buttons[source] = items
    return out, added
