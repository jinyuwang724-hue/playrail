"""Static detection for one installed game: the real executable, which upscaler /
frame-generation SDKs it ships (with versions), which graphics API it imports,
the engine, and any kernel anti-cheat. Nothing is executed or modified."""
import os
import re
from pathlib import Path

from . import pe

# file name -> (feature, family). Feature names are what the plan works with.
SDK_FILES = {
    "nvngx_dlss.dll": ("DLSS", "dlss"),
    "nvngx_dlssg.dll": ("DLSSG", "dlss"),
    "nvngx_dlssd.dll": ("DLSSD", "dlss"),
    "sl.interposer.dll": ("Streamline", "dlss"),
    "sl.dlss.dll": ("DLSS", "dlss"),
    "sl.dlss_g.dll": ("DLSSG", "dlss"),
    "sl.reflex.dll": ("Reflex", "dlss"),
    "libxess.dll": ("XeSS", "xess"),
    "libxess_dx11.dll": ("XeSS", "xess"),
    "libxess_fg.dll": ("XeFG", "xess"),
    "libxell.dll": ("XeLL", "xess"),
    "amd_fidelityfx_dx12.dll": ("FSR3.1", "fsr"),
    "amd_fidelityfx_vk.dll": ("FSR3.1", "fsr"),
    "amd_fidelityfx_upscaler_dx12.dll": ("FSR3.1", "fsr"),
    "amd_fidelityfx_upscaler_vk.dll": ("FSR3.1", "fsr"),
    "amd_fidelityfx_loader_dx12.dll": ("FSR3.1", "fsr"),
    "amd_fidelityfx_loader_vk.dll": ("FSR3.1", "fsr"),
    "amd_fidelityfx_framegeneration_dx12.dll": ("FSRFG", "fsr"),
    "amd_fidelityfx_framegeneration_vk.dll": ("FSRFG", "fsr"),
    "ffx_fsr2_api_x64.dll": ("FSR2", "fsr"),
    "ffx_fsr2_api_dx12_x64.dll": ("FSR2", "fsr"),
    "ffx_fsr2_api_vk_x64.dll": ("FSR2", "fsr"),
    "ffx_fsr3_x64.dll": ("FSR3", "fsr"),
    "ffx_fsr3upscaler_x64.dll": ("FSR3", "fsr"),
    "ffx_frameinterpolation_x64.dll": ("FSRFG", "fsr"),
    "ffx_backend_dx12_x64.dll": ("FSR3", "fsr"),
}
# Upscaler inputs OptiScaler can take over (frame-gen-only files are not inputs).
UPSCALER_INPUTS = ("DLSS", "XeSS", "FSR3.1", "FSR3", "FSR2")

# Kernel / client anti-cheat. Any hit = never patch.
ANTI_CHEAT = [
    ("EasyAntiCheat", re.compile(r"^(easyanticheat.*|start_protected_game\.exe|eac_launcher\.exe|easyanticheat_eos.*)$", re.I)),
    ("BattlEye", re.compile(r"^(battleye|be(service|client|launcher|daemon)\w*\.(exe|dll))$", re.I)),
    ("ACE", re.compile(r"^(anticheatexpert|ace-base\w*\.sys|sguard\w*\.exe|ace-(guard|tray|safe)\w*)$", re.I)),
    ("mhyprot", re.compile(r"^mhyprot\w*\.sys$", re.I)),
    ("XIGNCODE", re.compile(r"^(xigncode|x3\.xem|xhunter1\.sys)$", re.I)),
    ("nProtect", re.compile(r"^(gameguard|npgg\w*\.(des|erl)|npggnt\w*)$", re.I)),
    ("Vanguard", re.compile(r"^(vgc\.exe|vgk\.sys)$", re.I)),
    ("EQU8", re.compile(r"^equ8\w*", re.I)),
    ("PunkBuster", re.compile(r"^(pnkbstr[ab]\.exe|pb)$", re.I)),
    ("Denuvo Anti-Cheat", re.compile(r"^denuvo[-_ ]anti[-_ ]cheat\w*", re.I)),
    ("FACEIT", re.compile(r"^faceit\w*\.(exe|sys)$", re.I)),
]

GRAPHICS = {"d3d12.dll": "dx12", "d3d11.dll": "dx11", "vulkan-1.dll": "vulkan",
            "d3d9.dll": "dx9", "opengl32.dll": "opengl", "d3d8.dll": "dx8", "ddraw.dll": "ddraw"}

NOT_THE_GAME = re.compile(
    r"(unins|crash|report|redist|vc_?redist|dxsetup|dotnet|directx|setup|install|prereq|"
    r"easyanticheat|battleye|start_protected|cefprocess|cefsharp|webhelper|helper|updater|"
    r"7za?\.exe|python|ffmpeg|benchmark_?tool|unitycrash|ue4prereq|uecrash|vulkaninfo|"
    r"dxwebsetup|oalinst|physx|touchup|notification|activation|registration|steamworks)", re.I)
LAUNCHER = re.compile(r"(launcher|prelauncher|bootstrap|start\b|_start|loader)", re.I)
SKIP_DIRS = re.compile(r"^(_commonredist|commonredist|redist|redistributables|directx|dotnet|vcredist|"
                       r"__installer|installers?|support|\.git|logs?|screenshots?|saves?|mods?_backup)$", re.I)

MAX_DEPTH = 7
MAX_ENTRIES = 250_000


def _walk(root):
    root = Path(root)
    stack, seen = [(root, 0)], 0
    while stack:
        folder, depth = stack.pop()
        try:
            entries = list(os.scandir(folder))
        except OSError:
            continue
        for entry in entries:
            seen += 1
            if seen > MAX_ENTRIES:
                return
            try:
                if entry.is_dir(follow_symlinks=False):
                    if depth < MAX_DEPTH and not SKIP_DIRS.match(entry.name):
                        yield entry, depth, True
                        stack.append((Path(entry.path), depth + 1))
                    elif SKIP_DIRS.match(entry.name):
                        yield entry, depth, True  # still seen for anti-cheat names
                else:
                    yield entry, depth, False
            except OSError:
                continue


def _score_exe(path, size, game_name, imports):
    p = str(path)
    name = os.path.basename(p).lower()
    score = 0.0
    if name.endswith("-win64-shipping.exe") or name.endswith("-wingdk-shipping.exe"):
        score += 60
    if re.search(r"[\\/]binaries[\\/]win64[\\/]", p, re.I):
        score += 15
    if re.search(r"[\\/](bin[\\/]x64|x64|win64|bin64)[\\/]", p, re.I):
        score += 8
    if any(dll in imports for dll in GRAPHICS):
        score += 40
    if "dxgi.dll" in imports:
        score += 10
    if LAUNCHER.search(name):
        score -= 45
    stem = re.sub(r"[^a-z0-9]", "", name[:-4])
    title = re.sub(r"[^a-z0-9]", "", game_name.lower())
    if stem and title and (stem in title or title in stem):
        score += 15
    score += min(size / (1 << 20), 400) / 10  # bigger = more likely the game, capped
    return score


def _unity_api(exe):
    """API from the game's last Unity Player.log (LocalLow/<company>/<product>)."""
    info = os.path.splitext(exe)[0] + "_Data" + os.sep + "app.info"
    try:
        company, product = open(info, encoding="utf-8").read().splitlines()[:2]
        log = os.path.join(os.path.expandvars(r"%USERPROFILE%\AppData\LocalLow"), company, product, "Player.log")
        with open(log, encoding="utf-8", errors="replace") as f:
            head = f.read(65536)
    except (OSError, ValueError):
        return None
    m = re.search(r"Direct3D:\s*\n\s*Version:\s*Direct3D (\d+)", head)
    if m:
        return {"11": "dx11", "12": "dx12"}.get(m.group(1))
    return "vulkan" if "Vulkan API version" in head else None


def detect(game, placed=()):
    """Return a dict describing the game. ``placed`` = absolute paths OptiScaler
    files we installed ourselves (so we don't mistake them for game SDKs)."""
    root = Path(game["root"])
    placed = {os.path.normcase(p) for p in placed}
    exes, sdks, anti_cheat, engine = [], [], set(), set()
    agility = []
    for entry, depth, is_dir in _walk(root):
        name = entry.name
        low = name.lower()
        for label, pattern in ANTI_CHEAT:
            if pattern.match(low):
                anti_cheat.add(label)
        if is_dir:
            if low == "engine" and depth == 0 and os.path.isdir(os.path.join(entry.path, "Binaries")):
                engine.add("Unreal")
            continue
        if os.path.normcase(entry.path) in placed:
            continue
        if low.endswith(".exe") and not NOT_THE_GAME.search(low):
            try:
                exes.append((entry.path, entry.stat().st_size))
            except OSError:
                pass
        elif low in SDK_FILES:
            feature, family = SDK_FILES[low]
            sdks.append({"file": low, "feature": feature, "family": family,
                         "path": entry.path, "version": pe.file_version(entry.path)})
        elif low == "d3d12core.dll":
            agility.append(entry.path)
        elif low in ("unityplayer.dll", "gameassembly.dll"):
            engine.add("Unity")
        elif low.startswith("re_chunk_000.pak"):
            engine.add("RE Engine")
    if game.get("exe") and os.path.isfile(game["exe"]) and not any(
            os.path.normcase(e[0]) == os.path.normcase(game["exe"]) for e in exes):
        exes.append((game["exe"], os.path.getsize(game["exe"])))

    scored = []
    for path, size in exes:
        machine, imps = pe.imports(path)
        if machine == 0x14C:  # 32-bit: OptiScaler is 64-bit only
            scored.append((-1000, path, imps, machine))
            continue
        scored.append((_score_exe(path, size, game["name"], imps), path, imps, machine))
    scored.sort(key=lambda s: -s[0])
    exe = scored[0] if scored else None

    apis, exe_imports = set(), set()
    if exe:
        exe_imports = exe[2]
        apis = {GRAPHICS[d] for d in exe_imports if d in GRAPHICS}
        exe_dir = os.path.dirname(exe[1])
        # A D3D12 Agility SDK folder next to the exe (or one level down) means DX12.
        if any(os.path.normcase(os.path.dirname(os.path.dirname(a))) == os.path.normcase(exe_dir) or
               os.path.normcase(os.path.dirname(a)) == os.path.normcase(exe_dir) for a in agility):
            apis.add("dx12")
        if not apis and "dxgi.dll" in exe_imports:
            apis.add("dxgi")  # loads d3d11/d3d12 dynamically; runtime watch decides
    if exe and "Unity" in engine and not (apis - {"dxgi"}):
        # Unity picks the API at runtime (UnityPlayer.dll); its last Player.log says which.
        apis.discard("dxgi")
        apis.add(_unity_api(exe[1]) or "dx11")  # dx11 is Unity's Windows default
    if exe and any(p.lower().endswith("-shipping.exe") for p in [exe[1]]):
        engine.add("Unreal")

    # DLSS 1.x (e.g. Monster Hunter: World) has none of the inputs OptiScaler needs.
    for s in sdks:
        if s["feature"] == "DLSS" and s["version"] and _major(s["version"]) == 1:
            s["feature"] = "DLSS1"
    # Someone else's OptiScaler already in the exe folder (manual install / other tool).
    foreign = False
    if exe and exe[0] > -1000:
        exe_dir = os.path.dirname(exe[1])
        foreign = os.path.exists(os.path.join(exe_dir, "OptiScaler.ini")) and \
            not os.path.exists(os.path.join(exe_dir, "claw-optiscaler.json"))
        if foreign:  # its bundled SDK copies say nothing about the game
            sdks = [s for s in sdks if os.path.normcase(os.path.dirname(s["path"])) != os.path.normcase(exe_dir)]
    features = sorted({s["feature"] for s in sdks})
    versions = {}
    for s in sdks:
        versions.setdefault(s["feature"], s["version"] or "?")
    return {
        "key": game["key"], "name": game["name"], "root": str(root), "source": game.get("source"),
        "appid": game.get("appid"),
        "exe": exe[1] if exe and exe[0] > -1000 else None,
        "exe32": bool(exe and exe[3] == 0x14C),
        "exe_dir": os.path.dirname(exe[1]) if exe and exe[0] > -1000 else None,
        "exe_candidates": [p for _, p, _, _ in scored[:4]],
        "imports": sorted(d for d in exe_imports if d in GRAPHICS or d == "dxgi.dll"),
        "api": sorted(apis),
        "engine": sorted(engine),
        "features": features,
        "versions": versions,
        "sdks": sdks,
        "inputs": [f for f in UPSCALER_INPUTS if f in features],
        "anti_cheat": sorted(anti_cheat),
        "foreign_optiscaler": foreign,
        "exe_stamp": _stamp(exe[1]) if exe else None,
    }


def _major(version):
    try:
        return int(version.split(".")[0])
    except ValueError:
        return 0


def _stamp(path):
    try:
        st = os.stat(path)
        return [st.st_size, int(st.st_mtime)]
    except OSError:
        return None
