"""The games the handheld library knows about: Steam installs (appmanifests across
all library folders) and games added by hand to the library (local-games/games.json)."""
import json
import os
import re
from pathlib import Path

# Steam "apps" that are tools or runtimes, never games.
NOT_GAMES = {228980, 1070560, 1391110, 1493710, 1628350, 1826330, 2180100, 250820,
             223850,   # 3DMark (benchmark suite)
             993090}   # Lossless Scaling (tool)


def parse_vdf(text):
    """Text VDF ("key" "value" / "key" { ... }) to nested dicts, keys lower-cased."""
    tokens = re.findall(r'"((?:[^"\\]|\\.)*)"|([{}])', text)
    stack, current, key = [], {}, None
    for quoted, brace in tokens:
        if brace == "{":
            child = {}
            if key is not None:
                current[key.lower()] = child
            stack.append(current)
            current, key = child, None
        elif brace == "}":
            current = stack.pop() if stack else current
            key = None
        elif key is None:
            key = quoted
        else:
            current[key.lower()] = quoted.replace("\\\\", "\\")
            key = None
    return current


def steam_root():
    try:
        import winreg
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam") as k:
            return Path(winreg.QueryValueEx(k, "SteamPath")[0])
    except OSError:
        default = Path(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")) / "Steam"
        return default if default.exists() else None


def steam_libraries(root=None):
    root = root or steam_root()
    if not root:
        return []
    libs = [root]
    try:
        data = parse_vdf((root / "steamapps" / "libraryfolders.vdf").read_text(encoding="utf-8", errors="replace"))
        for entry in data.get("libraryfolders", {}).values():
            if isinstance(entry, dict) and entry.get("path"):
                libs.append(Path(entry["path"]))
    except OSError:
        pass
    seen, out = set(), []
    for lib in libs:
        key = os.path.normcase(os.path.normpath(str(lib)))
        if key not in seen and (lib / "steamapps").is_dir():
            seen.add(key)
            out.append(lib)
    return out


def steam_games(root=None):
    games = []
    for lib in steam_libraries(root):
        for manifest in sorted((lib / "steamapps").glob("appmanifest_*.acf")):
            try:
                app = parse_vdf(manifest.read_text(encoding="utf-8", errors="replace")).get("appstate", {})
                appid = int(app.get("appid", 0))
            except (OSError, ValueError):
                continue
            if not appid or appid in NOT_GAMES or not app.get("installdir"):
                continue
            path = lib / "steamapps" / "common" / app["installdir"]
            if path.is_dir():
                games.append({"key": f"steam-{appid}", "source": "steam", "appid": appid,
                              "name": app.get("name") or app["installdir"], "root": str(path),
                              "buildid": app.get("buildid", "")})
    return games


def local_games(path=None):
    if path is None:
        base = os.environ.get("LOCALAPPDATA") or str(Path.home() / "AppData" / "Local")
        path = Path(base) / "ClawToolbox" / "data" / "local-games" / "games.json"
    try:
        entries = json.loads(Path(path).read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return []
    games = []
    for entry in entries if isinstance(entries, list) else []:
        exe = entry.get("exe") or ""
        root = entry.get("dir") or (os.path.dirname(exe) if exe else "")
        if not root or not os.path.isdir(root):
            continue
        games.append({"key": f"local-{entry.get('id')}", "source": "local", "appid": entry.get("steamAppId"),
                      "name": entry.get("name") or os.path.basename(root), "root": root, "exe": exe})
    return games


def all_games():
    games, seen = [], set()
    for game in steam_games() + local_games():
        root = os.path.normcase(os.path.normpath(game["root"]))
        if root in seen:
            continue
        seen.add(root)
        games.append(game)
    return games


def find(query, games=None):
    """Match a game by key, appid or (part of) its name."""
    games = games if games is not None else all_games()
    q = str(query).strip().casefold()
    for game in games:
        if q in (game["key"].casefold(), str(game.get("appid") or "").casefold()):
            return game
    exact = [g for g in games if g["name"].casefold() == q]
    if exact:
        return exact[0]
    part = [g for g in games if q in g["name"].casefold()]
    if len(part) == 1:
        return part[0]
    if part:
        raise LookupError("多个游戏匹配: " + ", ".join(g["name"] for g in part))
    raise LookupError(f"找不到游戏: {query}")
