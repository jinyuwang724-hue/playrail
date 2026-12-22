"""小黄鸭 per game: pad key <-> LS hotkey. Run: python tests/lossless_game_test.py [app folder]"""
import asyncio, importlib.util, sys, tempfile, unittest
from pathlib import Path
from types import SimpleNamespace as NS

APP = Path(sys.argv.pop(1)) if len(sys.argv) > 1 else Path(__file__).resolve().parents[1] / "plugin"
sys.path.insert(0, str(APP))


def load(name):
    spec = importlib.util.spec_from_file_location("t_" + name, APP / (name + ".py"))
    module = importlib.util.module_from_spec(spec); spec.loader.exec_module(module)
    return module


lg, ls, il = load("claw_lossless_game"), load("claw_lossless"), load("claw_input_layer")
GAME = {"exe": r"C:\g\Game.exe"}


class Layer:
    def __init__(self, folder):
        self.layouts, self.saves = il.Layouts(folder), 0
    __init__.__globals__["default_layout"] = il.default_layout

    async def save_layout(self, layout, game=None):
        self.saves += 1
        self.layouts.save(layout, game)


class Service:
    def __init__(self, data):
        self._data, self._input, self._lossless_lock = data, Layer(Path(data) / "layouts"), asyncio.Lock()
        self._lossless_editor = ls.SettingsEditor(data, Path(data) / "Settings.xml")
        editor = self._lossless_editor
        editor.atomic_write(editor.prepare({"revision": "missing", "globalValues": {}, "remove": [], "profiles": [
            {"index": None, "values": {"Title": "g", "Path": GAME["exe"], "AutoScale": True}}]})["after"])

    async def game_settings_get(self, item): return {"exe": item["exe"], "lossless": {"configured": True}}
    async def note_game_launch(self, value): return {}

    async def _save_lossless_settings(self, value, start_if_stopped=False):
        editor = self._lossless_editor
        editor.atomic_write(editor.prepare(value)["after"])
        return {"warning": ""}


class Tests(unittest.IsolatedAsyncioTestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(); self.addCleanup(self.tmp.cleanup)
        cls = type("S", (Service,), {})
        self.methods = set()
        self.module = NS(Service=cls, _lossless_module=NS(hotkey_text=ls.hotkey_text, parse_hotkey=ls.parse_hotkey,
                         SettingsEditor=ls.SettingsEditor, LaunchController=type("C", (ls.LaunchController,), {})))
        import logging
        lg.hook(self.module, self.methods, logging)
        self.s = cls(self.tmp.name)

    def keys(self):
        b = (self.s._input.layouts.get("Game.exe") or {}).get("buttons", {})
        return {(k, i.get("chordWith")): i["command"].get("keys") for k, v in b.items() for i in v if i["command"]["type"] == "keyboard"}

    async def test_bind_change_hotkey_clear(self):
        self.assertEqual(self.methods, {"lossless_pad", "lossless_hotkey"})
        st = (await self.s.game_settings_get(GAME))["lossless"]
        self.assertEqual((st["hotkey"], st["padKey"]), ("Ctrl+Alt+S", None))
        st = await self.s.lossless_pad(GAME, {"source": "M1"})
        self.assertEqual(st["padKey"], "M1")
        self.assertEqual(self.keys(), {("M1", None): ["LCtrl", "LAlt", "S"]})
        # hotkey changed here: layout follows
        self.assertEqual((await self.s.lossless_hotkey("Shift+F9"))["hotkey"], "Shift+F9")
        self.assertEqual(self.keys(), {("M1", None): ["LShift", "F9"]})
        # re-record as combo: the old one goes, A keeps passing through
        st = await self.s.lossless_pad(GAME, {"source": "A", "chordWith": "Back"})
        self.assertEqual((st["padKey"], self.keys()), ("View + A", {("A", "Back"): ["LShift", "F9"]}))
        self.assertEqual(self.s._input.layouts.get("Game.exe")["buttons"]["A"][0]["command"], {"type": "gamepad", "button": "A"})
        # hotkey changed in LS itself: picked up at the next read
        e = self.s._lossless_editor
        e.atomic_write(e.prepare({"revision": e.read()["revision"], "globalValues": {"Hotkey": "Ctrl+Num1".replace("Num1", "NumPad1")}, "profiles": [], "remove": []})["after"])
        self.assertEqual((await self.s.game_settings_get(GAME))["lossless"]["padKey"], "View + A")
        self.assertEqual(self.keys(), {("A", "Back"): ["LCtrl", "Num1"]})
        self.assertIsNone((await self.s.lossless_pad(GAME, None))["padKey"])
        self.assertIsNone(self.s._input.layouts.get("Game.exe"))     # layout we created is gone again

    async def test_conflicts_and_bare_keys(self):
        self.assertEqual((await self.s.lossless_pad(GAME, {"source": "A"}))["conflict"], "手柄 A")
        self.assertIsNone(self.s._input.layouts.get("Game.exe"))
        self.assertEqual((await self.s.lossless_pad(GAME, {"source": "A"}, True))["padKey"], "A")
        for bad in ("S", "Space", "5"):
            with self.assertRaises(ValueError): await self.s.lossless_hotkey(bad)
        self.assertEqual((await self.s.lossless_hotkey("F10"))["hotkey"], "F10")

    async def test_users_own_layout_is_kept(self):
        own = il.default_layout()
        own["buttons"]["M2"] = [lg.pad._activator("regular", {"type": "keyboard", "keys": ["Insert"]})]
        await self.s._input.save_layout(own, "Game.exe")
        self.assertEqual((await self.s.lossless_pad(GAME, {"source": "M2"}))["conflict"], "Insert")
        await self.s.lossless_pad(GAME, {"source": "M1"})
        await self.s.lossless_pad(GAME, None)
        self.assertEqual(list(self.s._input.layouts.get("Game.exe")["buttons"]), ["M2"])

    async def test_half_written_file(self):
        import threading, time
        path = self.s._lossless_editor.path; whole = path.read_bytes()
        path.write_bytes(whole[:200]); threading.Timer(.4, path.write_bytes, [whole]).start()
        self.assertEqual((await self.s.lossless_hotkey("Alt+F2"))["hotkey"], "Alt+F2")
        t = time.monotonic()
        await self.s.lossless_hotkey("Alt+F3")
        self.assertGreater(time.monotonic() - t, 1.8)     # LS just restarted: not killed straight away

    async def test_launch_starts_app(self):
        started = []
        config = NS(exe=lambda: "ls.exe", pids=lambda exe: started)
        c = self.module._lossless_module.LaunchController(config, self.s._lossless_editor, None, NS(foreground=lambda: {}), started.append, self.tmp.name)
        await c.launch({"exe": GAME["exe"]}); await c.close()
        self.assertEqual(started, ["ls.exe"])
        started.clear()
        c.closed = False
        await c.launch({"exe": r"C:\other\x.exe"}); await c.close()
        self.assertEqual(started, [])


unittest.main()
