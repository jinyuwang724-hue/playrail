"""取消启动（游戏库启动画面上按 B / 点 ✕）：结束这次刚启动的游戏进程。

只动「exe 在这款游戏安装目录里、且是这次启动之后才起来的」进程，再加上它们这次启动后生出的子进程。
Steam 是管理员运行的，它拉起的游戏也是，游戏库自己结束不了，所以交给后台已有的提权 kill。
"""
import ctypes
import ctypes.wintypes as W
import ntpath
import os
import time

_EPOCH = 116444736000000000  # 1601 → 1970，单位 100 ns
_NEVER = {"steam.exe", "steamwebhelper.exe", "steamservice.exe", "explorer.exe", "dwm.exe", "csrss.exe",
          "winlogon.exe", "services.exe", "lsass.exe", "svchost.exe", "conhost.exe", "pythonw.exe", "python.exe"}


class _Entry(ctypes.Structure):
    _fields_ = [("size", W.DWORD), ("usage", W.DWORD), ("pid", W.DWORD), ("heap", ctypes.c_size_t),
                ("module", W.DWORD), ("threads", W.DWORD), ("parent", W.DWORD), ("priority", W.LONG),
                ("flags", W.DWORD), ("name", W.WCHAR * 260)]


def _k():
    k = ctypes.WinDLL("kernel32", use_last_error=True)
    k.CreateToolhelp32Snapshot.argtypes, k.CreateToolhelp32Snapshot.restype = [W.DWORD, W.DWORD], W.HANDLE
    k.Process32FirstW.argtypes = k.Process32NextW.argtypes = [W.HANDLE, ctypes.POINTER(_Entry)]
    k.OpenProcess.argtypes, k.OpenProcess.restype = [W.DWORD, W.BOOL, W.DWORD], W.HANDLE
    k.QueryFullProcessImageNameW.argtypes = [W.HANDLE, W.DWORD, W.LPWSTR, ctypes.POINTER(W.DWORD)]
    k.GetProcessTimes.argtypes = [W.HANDLE] + [ctypes.POINTER(W.FILETIME)] * 4
    k.CloseHandle.argtypes = [W.HANDLE]
    return k


def processes():
    """[{pid, parent, name, path, created(unix 秒)}]"""
    k = _k()
    snap = k.CreateToolhelp32Snapshot(2, 0)
    if snap in (None, ctypes.c_void_p(-1).value):
        return []
    out, e = [], _Entry()
    e.size = ctypes.sizeof(e)
    try:
        more = k.Process32FirstW(snap, ctypes.byref(e))
        while more:
            path, created = "", 0.0
            h = k.OpenProcess(0x1000, False, e.pid)
            if h:
                try:
                    buf, size = ctypes.create_unicode_buffer(32768), W.DWORD(32768)
                    if k.QueryFullProcessImageNameW(h, 0, buf, ctypes.byref(size)):
                        path = buf.value
                    c, x, kt, ut = W.FILETIME(), W.FILETIME(), W.FILETIME(), W.FILETIME()
                    if k.GetProcessTimes(h, ctypes.byref(c), ctypes.byref(x), ctypes.byref(kt), ctypes.byref(ut)):
                        created = (((c.dwHighDateTime << 32) | c.dwLowDateTime) - _EPOCH) / 1e7
                finally:
                    k.CloseHandle(h)
            out.append(dict(pid=e.pid, parent=e.parent, name=e.name.lower(), path=path, created=created))
            more = k.Process32NextW(snap, ctypes.byref(e))
    finally:
        k.CloseHandle(snap)
    return out


def _check_folder(folder):
    if not isinstance(folder, str) or not folder.strip():
        raise ValueError("游戏目录为空")
    f = ntpath.normcase(ntpath.normpath(folder.strip()))
    drive, rest = ntpath.splitdrive(f)
    if not drive or len([p for p in rest.split("\\") if p]) < 2:
        raise ValueError("游戏目录太浅")
    if not os.path.isdir(f):
        raise ValueError("游戏目录不存在")
    windows = ntpath.normcase(os.environ.get("WINDIR", r"C:\Windows")).rstrip("\\")
    if f == windows or f.startswith(windows + "\\"):
        raise ValueError("不能是系统目录")
    if os.path.exists(ntpath.join(f, "steam.exe")):
        raise ValueError("不能是 Steam 目录")
    return f.rstrip("\\") + "\\"


def targets(folder, since):
    """这次启动起来的游戏进程：exe 在游戏目录里且在 since 之后创建；外加它们之后创建的子孙进程。"""
    root = _check_folder(folder)
    if not isinstance(since, (int, float)) or since < time.time() - 600 or since > time.time() + 5:
        raise ValueError("启动时间不对")
    since -= 3
    procs = [p for p in processes() if p["pid"] not in (0, 4, os.getpid()) and p["created"] >= since]
    picked = {p["pid"]: p for p in procs
              if p["path"] and ntpath.normcase(p["path"]).startswith(root) and p["name"] not in _NEVER
              and not p["name"].startswith("claw")}
    grew = True
    while grew:
        grew = False
        for p in procs:
            if p["pid"] not in picked and p["parent"] in picked and p["created"] >= picked[p["parent"]]["created"] \
                    and p["name"] not in _NEVER and not p["name"].startswith("claw"):
                picked[p["pid"]] = p
                grew = True
    return list(picked.values())


def still(p):
    """kill 前再确认一次：同一个 pid 还是同一个进程。"""
    return any(q["pid"] == p["pid"] and abs(q["created"] - p["created"]) < 0.01 for q in processes())
