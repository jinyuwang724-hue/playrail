"""While games run: record which graphics DLLs each one really loaded (and whether
our proxy got loaded), and after it exits judge the OptiScaler run from its log
and the Windows crash log. A crash with OptiScaler in place rolls it back and
marks the game incompatible."""
import ctypes
from ctypes import wintypes as W
import os
import re
import subprocess
import threading
import time

from . import core, install

GRAPHICS = {"d3d12.dll": "dx12", "d3d11.dll": "dx11", "vulkan-1.dll": "vulkan", "d3d9.dll": "dx9",
            "opengl32.dll": "opengl"}
TH32CS_SNAPPROCESS, TH32CS_SNAPMODULE, TH32CS_SNAPMODULE32 = 0x2, 0x8, 0x10


class PROCESSENTRY32W(ctypes.Structure):
    _fields_ = [("dwSize", W.DWORD), ("cntUsage", W.DWORD), ("th32ProcessID", W.DWORD),
                ("th32DefaultHeapID", ctypes.c_void_p), ("th32ModuleID", W.DWORD), ("cntThreads", W.DWORD),
                ("th32ParentProcessID", W.DWORD), ("pcPriClassBase", ctypes.c_long), ("dwFlags", W.DWORD),
                ("szExeFile", W.WCHAR * 260)]


class MODULEENTRY32W(ctypes.Structure):
    _fields_ = [("dwSize", W.DWORD), ("th32ModuleID", W.DWORD), ("th32ProcessID", W.DWORD),
                ("GlblcntUsage", W.DWORD), ("ProccntUsage", W.DWORD), ("modBaseAddr", ctypes.c_void_p),
                ("modBaseSize", W.DWORD), ("hModule", W.HMODULE), ("szModule", W.WCHAR * 256),
                ("szExePath", W.WCHAR * 260)]


_k = ctypes.WinDLL("kernel32", use_last_error=True)
_k.CreateToolhelp32Snapshot.argtypes = [W.DWORD, W.DWORD]
_k.CreateToolhelp32Snapshot.restype = W.HANDLE
_k.Process32FirstW.argtypes = _k.Process32NextW.argtypes = [W.HANDLE, ctypes.POINTER(PROCESSENTRY32W)]
_k.Module32FirstW.argtypes = _k.Module32NextW.argtypes = [W.HANDLE, ctypes.POINTER(MODULEENTRY32W)]
_k.CloseHandle.argtypes = [W.HANDLE]
_k.OpenProcess.argtypes = [W.DWORD, W.BOOL, W.DWORD]
_k.OpenProcess.restype = W.HANDLE
_k.QueryFullProcessImageNameW.argtypes = [W.HANDLE, W.DWORD, W.LPWSTR, ctypes.POINTER(W.DWORD)]
INVALID = ctypes.c_void_p(-1).value


def processes():
    """[(pid, exe name lower)]"""
    snap = _k.CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0)
    if snap == INVALID:
        return []
    out = []
    try:
        e = PROCESSENTRY32W()
        e.dwSize = ctypes.sizeof(e)
        ok = _k.Process32FirstW(snap, ctypes.byref(e))
        while ok:
            out.append((e.th32ProcessID, e.szExeFile.lower()))
            ok = _k.Process32NextW(snap, ctypes.byref(e))
    finally:
        _k.CloseHandle(snap)
    return out


def image_path(pid):
    h = _k.OpenProcess(0x1000, False, pid)  # PROCESS_QUERY_LIMITED_INFORMATION
    if not h:
        return None
    try:
        buf, size = ctypes.create_unicode_buffer(32768), W.DWORD(32768)
        return buf.value if _k.QueryFullProcessImageNameW(h, 0, buf, ctypes.byref(size)) else None
    finally:
        _k.CloseHandle(h)


def modules(pid):
    """{lower name: [full paths]} (a proxy shares its name with the system DLL);
    None when access is denied (e.g. elevated game)."""
    snap = _k.CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, pid)
    if snap == INVALID:
        return None
    out = {}
    try:
        m = MODULEENTRY32W()
        m.dwSize = ctypes.sizeof(m)
        ok = _k.Module32FirstW(snap, ctypes.byref(m))
        while ok:
            out.setdefault(m.szModule.lower(), []).append(m.szExePath)
            ok = _k.Module32NextW(snap, ctypes.byref(m))
    finally:
        _k.CloseHandle(snap)
    return out


def describe_modules(mods, exe_dir, proxy=None):
    api = sorted({GRAPHICS[n] for n in mods if n in GRAPHICS})
    info = {"api": api, "sdk": sorted(n for n in mods if re.match(r"(nvngx|libxess|libxell|amd_fidelityfx|ffx_|sl\.)", n))}
    if proxy:
        info["proxy_loaded"] = any(os.path.normcase(os.path.dirname(p)) == os.path.normcase(exe_dir)
                                   for p in mods.get(proxy.lower(), []))
    info["fakenvapi_loaded"] = "fakenvapi.dll" in mods
    return info


# ------------------------------------------------------------------ log

LOG_PATTERNS = [
    # (label, regex) — evidence lines in OptiScaler.log (strings from OptiScaler 0.9.5 / v10)
    ("version", re.compile(r"OptiScaler v?([\d.]+[\w.\-]*) .*loaded", re.I)),
    ("working_as", re.compile(r"OptiScaler working as (\S+)", re.I)),
    ("upscaler", re.compile(r"Creating new (\S+) (?:upscaler|feature)|Creating (\S+) upscaler feature", re.I)),
    ("fsr4_model", re.compile(r"FSR ?4.*(model|INT8|FP8|Lite)", re.I)),
    ("fg", re.compile(r"XeFG swapchain created|XeFG_Dx12::Activate SetEnabled: true|FSR ?FG.*(created|activ)", re.I)),
    ("spoof", re.compile(r"DxgiSpoofing|fakenvapi initialized", re.I)),
    ("error", re.compile(r"\[E\] (?!StreamlineHooks)|Can't create this feature|_createContext error|Not inited", re.I)),
]


def verify_log(key):
    man = install.load_manifest(key)
    if not man:
        return {"installed": False}
    path = os.path.join(man["exe_dir"], "OptiScaler.log")
    if not os.path.exists(path):
        return {"installed": man.get("state") == "applied", "log": None,
                "verdict": "not_loaded", "why": "没有 OptiScaler.log (代理 DLL 没被游戏加载)"}
    with open(path, encoding="utf-8", errors="replace") as f:
        lines = f.readlines()
    hits = {label: [] for label, _ in LOG_PATTERNS}
    for line in lines:
        for label, rx in LOG_PATTERNS:
            if rx.search(line) and len(hits[label]) < 12:
                hits[label].append(line.strip()[:240])
    feature_lines = [l.strip()[:240] for l in lines if re.search(r"feature|upscaler|backend|xefg|fsr4|model", l, re.I)]
    upscalers = sorted({(m.group(1) or m.group(2)).lower() for l in lines for m in [LOG_PATTERNS[2][1].search(l)] if m})
    verdict = "upscaler_active" if upscalers else "loaded_no_upscaler"
    return {"installed": True, "log": path, "lines": len(lines), "mtime": int(os.path.getmtime(path)),
            "verdict": verdict, "upscalers": upscalers, "fg_active": bool(hits["fg"]), "evidence": hits, "feature_lines": feature_lines[-40:]}


def crash_events(exe_name, since):
    """Windows Error Reporting 'Application Error' events for exe since epoch secs."""
    ms = max(1000, int((time.time() - since) * 1000) + 60000)
    q = f"*[System[Provider[@Name='Application Error'] and TimeCreated[timediff(@SystemTime) <= {ms}]]]"
    try:
        res = subprocess.run(["wevtutil", "qe", "Application", f"/q:{q}", "/f:text", "/c:20", "/rd:true"],
                             capture_output=True, text=True, timeout=20, creationflags=0x08000000,
                             encoding="utf-8", errors="replace")
    except (OSError, subprocess.TimeoutExpired):
        return []
    events = res.stdout.split("Event[")
    return [e.strip()[:600] for e in events if exe_name.lower() in e.lower()]


# ------------------------------------------------------------------ watcher

class Watcher:
    """Polls the process list (cheap: names only) every few seconds and looks
    closer only at processes whose exe name belongs to a scanned game."""

    def __init__(self, interval=4.0, log=None, auto_rollback=True):
        self.interval, self.log, self.auto_rollback = interval, log or (lambda *_: None), auto_rollback
        self.running = {}  # pid -> state
        self._stop = threading.Event()
        self._names, self._names_at = {}, 0.0

    def _game_names(self):
        if time.time() - self._names_at > 60:
            names = {}
            for key, s in core.load_scan().items():
                if s.get("exe"):
                    names.setdefault(os.path.basename(s["exe"]).lower(), []).append((key, s))
            self._names, self._names_at = names, time.time()
        return self._names

    def tick(self):
        names = self._game_names()
        alive = set()
        for pid, exe in processes():
            if exe not in names:
                continue
            alive.add(pid)
            st = self.running.get(pid)
            if st is None:
                path = image_path(pid) or ""
                match = next(((k, s) for k, s in names[exe]
                              if os.path.normcase(path) == os.path.normcase(s["exe"])), None)
                if not match:
                    self.running[pid] = {"ignore": True}
                    continue
                key, s = match
                man = install.load_manifest(key)
                st = self.running[pid] = {"key": key, "exe": s["exe"], "exe_dir": s["exe_dir"], "start": time.time(),
                                          "checked": 0, "proxy": (man or {}).get("want", {}).get("proxy")
                                          if man and man.get("state") == "applied" else None}
                self.log(f"start {key} pid={pid}")
            if st.get("ignore"):
                continue
            age = time.time() - st["start"]
            if (st["checked"] == 0 and age > 12) or (st["checked"] and age - st["checked"] > 45 and age < 300):
                mods = modules(pid)
                st["checked"] = age
                if mods is None:
                    st["denied"] = True
                    continue
                info = describe_modules(mods, st["exe_dir"], st.get("proxy"))
                st["info"] = info
                if info.get("proxy_loaded"):
                    # OptiScaler itself pulls in d3d11/vulkan for its interop paths,
                    # so these modules don't say what the game renders with.
                    info["api_with_optiscaler"] = info.pop("api")
                core.record_runtime(st["key"], {**info, "exe": st["exe"]})
                self.log(f"modules {st['key']}: {info}")
        for pid in [p for p in self.running if p not in alive]:
            st = self.running.pop(pid)
            if not st.get("ignore"):
                self._exited(st)

    def _exited(self, st):
        key, lived = st["key"], time.time() - st["start"]
        if not st.get("proxy"):
            return
        crashes = crash_events(os.path.basename(st["exe"]), st["start"])
        if not crashes:
            try:  # files are unlocked now: repair anything a game update replaced
                with core.LOCK:
                    core.pre_launch(key)
            except Exception as exc:
                self.log(f"repair {key}: {exc!r}")
        log = verify_log(key)
        session = {"lived": int(lived), "crash": bool(crashes), "log_verdict": log.get("verdict"),
                   "proxy_loaded": (st.get("info") or {}).get("proxy_loaded")}
        self.log(f"exit {key}: {session}")
        if crashes and self.auto_rollback and (install.load_manifest(key) or {}).get("previous"):
            with core.LOCK:   # crashed on a freshly upgraded release: back to the one that worked
                core.revert_upgrade(key, log=self.log)
            return
        if crashes:
            if self.auto_rollback:
                with core.LOCK:
                    core.rollback(key)
            core.set_verdict(key, verdict="incompatible", why="装了 OptiScaler 后游戏崩溃", crash=crashes[0][:400],
                             session=session)
        elif log.get("verdict") == "upscaler_active":
            core.set_verdict(key, verdict="verified", why="", session=session, upscalers=log.get("upscalers"))
            install.set_log_level(key, 4)  # verified: keep only errors from now on
        elif core.verdicts().get(key, {}).get("verdict") == "verified" and not log.get("evidence", {}).get("error"):
            # verified games log errors only, so a clean session says nothing new: keep the verdict
            core.set_verdict(key, verdict="verified", session=session)
        else:
            core.set_verdict(key, verdict="applied", why=log.get("why", "还没看到超分启用"), session=session)
        if not crashes:
            try:  # ran fine on this release: no way back needed; then a newer cached one goes in now
                with core.LOCK:
                    core.settle_upgrade(key)
                    core.upgrade(key, log=self.log)
            except Exception as exc:
                self.log(f"upgrade {key}: {exc!r}")

    def run_forever(self):
        while not self._stop.is_set():
            try:
                self.tick()
            except Exception as exc:  # never let the watcher die
                self.log(f"watcher error: {exc!r}")
            self._stop.wait(self.interval)

    def start(self):
        t = threading.Thread(target=self.run_forever, name="claw-upscale-watch", daemon=True)
        t.start()
        return t

    def stop(self):
        self._stop.set()


def start_in_agent(logger):
    """Entry point for the agent: one daemon thread, never raises."""
    try:
        return Watcher(log=lambda m: logger.info("upscale: %s", m)).start()
    except Exception:
        logger.exception("upscale watcher not started")
        return None
