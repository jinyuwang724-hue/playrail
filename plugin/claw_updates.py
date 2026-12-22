"""Model-matched driver, BIOS and controller updates from MSI China, plus Intel's own drivers.

The elevated helper installs signed INF packages through Windows PnPUtil.
BIOS and controller firmware use their own installers.
Intel: the catalogue Intel's own assistant reads (dsadata.intel.com, a zip holding
software-configurations.json). Its installers are downloaded here and run by bin/ClawSignedInstall.exe,
started elevated, which checks the SHA1 and Intel's Authenticode signature first (12-13).
"""
import asyncio
import ctypes
import html
import io
import json
import logging
import os
from pathlib import Path
import re
import subprocess
import time
from urllib.parse import quote, unquote, urlsplit, urlunsplit
import urllib.request
import zipfile

MSI_PRODUCT = "Claw-8-EX-AI-Plus-CG3EMX"
MSI_API = "https://www.msi.cn/api/v1/product/support/panel?product={}&type={}"
MSI_DOWNLOAD = "download.msi.cn"
MSI_CATALOG = Path(__file__).with_name("claw_msi_cn_catalog.json")
MSI_KINDS = ("bios", "driver", "firmware")
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)
UA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36 Edg/130.0.0.0"

INTEL_CATALOG = "https://dsadata.intel.com/data/zh-CN"
INTEL_HOST = "downloadmirror.intel.com"
INTEL_INSTALLER = Path(__file__).with_name("bin") / "ClawSignedInstall.exe"
# Silent switches of Intel's installers, by file name.
# 12-14: the Wi-Fi / Bluetooth packages are Intel's SFX bundles; "-q" is not theirs and opened the wizard.
# Their own switches are /quiet (no UI, but reboots on its own) and /norestart (passes REBOOT=ReallySuppress).
INTEL_SWITCHES = (("gfx_win_", "-s"), ("WiFi-", "/quiet /norestart"), ("BT-", "/quiet /norestart"), ("npu_win_", "-s"))
# 12-13 实测：换显卡驱动时屏幕黑几秒，游戏库的画面设备丢了会自己重开
GRAPHICS_NOTE = "更新时会黑屏几秒"
CHINESE = {"Graphics": "显卡驱动", "Network": "网络驱动", "Wireless": "无线网卡驱动", "Bluetooth": "蓝牙驱动", "Chipset": "芯片组驱动"}

# Representative hardware IDs on MSI Claw 8 EX (MS-1T91).
MSI_DRIVERS = {
    "Intel Graphics Driver": r"PCI\VEN_8086&DEV_B080",
    "Intel Bluetooth Driver": r"PCI\VEN_8086&DEV_E476",
    "Intel Wireless LAN Driver": r"PCI\VEN_8086&DEV_E440",
    "Intel NPU Driver": r"PCI\VEN_8086&DEV_B03E",
    "Intel Chipset Driver": r"PCI\VEN_8086&DEV_E422",
    "Intel Management Engine Driver": r"PCI\VEN_8086&DEV_E470",
    "Intel Serial IO Driver": r"PCI\VEN_8086&DEV_E450",
    "Intel Platform Monitoring Technology Driver": r"PCI\VEN_8086&DEV_B07D",
    "Intel Smart Sound Technology driver": r"PCI\VEN_8086&DEV_E428",
    "Intel Dynamic Tuning Driver": r"SWC\VID8086_DTT_0001",
    "Intel Game Assist Driver": r"SWC\VID8086_DTT_GA_1.0",
    "Intel PPM Provision Driver": r"SWC\VID8086_PPM_1008_1.0",
    "Intel IPF Driver": r"ACPI\VEN_INTC&DEV_10D9",
    "Intel Trusted Execution Technology Driver": r"ACPI\VEN_INTC&DEV_1025",
    "Intel HID Event Filter": r"ACPI\VEN_INTC&DEV_10CC",
    "DTS Driver": r"SWC\VEN_DTSI&AID_DTSI2",
    "IntelliGo APO Driver": r"SWC\VEN_IGO&CID_APO",
    "Goodix FingerPrinter Driver": r"USB\VID_27C6&PID_6090",
    "Realtek Card Reader Driver": r"PCI\VEN_10EC&DEV_5264",
    "Realtek Audio Driver": r"SOUNDWIRE\SDCA_FUNCTION_10&MAN_025D&FUNC_0721&TYPE_01",
    "Integrated Sensor Solution": r"PCI\VEN_8086&DEV_E445",
}


def version_key(text):
    """32.0.101.9150 → (32, 0, 101, 9150); E1T91IMS.10D → ('E1T91IMS', 0x10D); 0419 → (4, 19)."""
    text = (text or "").strip()
    m = re.fullmatch(r"([A-Z0-9]+)\.([0-9A-F]+)", text, re.I)
    if m and not text.replace(".", "").isdigit():
        return (m.group(1).upper(), int(m.group(2), 16))
    if re.fullmatch(r"\d{4}", text):  # pad firmware as the pad reports it
        return (int(text[:2]), int(text[2:]))
    return tuple(int(p) for p in re.findall(r"\d+", text))


def newer(latest, current):
    try:
        a, b = version_key(latest), version_key(current)
        return type(a[0]) is type(b[0]) and a > b if a and b else False
    except (TypeError, ValueError):
        return False


def _device(drivers, hwid):
    hwid = hwid.upper()
    for d in drivers:
        if d["hwid"].upper().startswith(hwid):
            return d
    return None


def domestic_package(url):
    uri = urlsplit(url)
    if uri.scheme != "https" or uri.netloc not in ("download.msi.com", MSI_DOWNLOAD):
        return None
    if not uri.path.lower().endswith(".zip"):
        return None
    return urlunsplit(("https", MSI_DOWNLOAD, quote(uri.path, safe="/%()"), "", ""))


def edge_path():
    for base in (os.environ.get("ProgramFiles(x86)"), os.environ.get("ProgramFiles")):
        if base and (Path(base) / "Microsoft" / "Edge" / "Application" / "msedge.exe").exists():
            return Path(base) / "Microsoft" / "Edge" / "Application" / "msedge.exe"
    raise RuntimeError("找不到 Edge，没法读微星官网")


def msi_fetch(kind, profile):
    """The MSI China support API is read through a headless Edge."""
    out = subprocess.run([str(edge_path()), "--headless=new", "--disable-gpu", "--no-first-run", "--no-default-browser-check",
                          "--no-proxy-server", "--disable-background-networking",
                          f"--user-data-dir={profile}", f"--user-agent={UA}", "--dump-dom", MSI_API.format(MSI_PRODUCT, kind)],
                         capture_output=True, timeout=20, creationflags=NO_WINDOW)
    page = out.stdout.decode("utf-8", "replace")
    m = re.search(r"<pre[^>]*>(.*)</pre>", page, re.S)
    if not m:
        raise RuntimeError("微星官网没有返回数据")
    data = json.loads(html.unescape(m.group(1)))
    if (data.get("status") or {}).get("code") != 200:
        raise RuntimeError("微星官网返回错误")
    items = []
    for group, rows in ((data.get("result") or {}).get("downloads") or {}).items():
        if isinstance(rows, list):
            items += [r for r in rows if isinstance(r, dict) and r.get("download_url")]
    return items


def msi_updates(rows_by_kind, drivers, bios, pad_firmware):
    found = []
    for kind, rows in rows_by_kind.items():
        for r in rows:
            title, latest = r.get("download_title") or "", r.get("download_version") or ""
            url = domestic_package(r["download_url"])
            if not url:
                continue
            sha = re.search(r"[0-9a-fA-F]{64}", r.get("download_sha256") or "")
            item = {"id": f"msi:{r.get('download_id')}", "vendor": "msi", "latest": latest, "date": r.get("download_release") or "",
                    "url": url, "size": r.get("download_size"), "sha256": sha.group(0) if sha else "", "kind": "zip", "silent": True}
            if kind == "bios":
                if bios and newer(latest, bios):
                    found.append({**item, "title": "BIOS", "current": bios, "run": "FLASHWIN.bat", "args": "",
                                  "confirm": True, "needsPower": True, "note": "更新完会自动重启"})
            elif kind == "firmware":
                if pad_firmware and newer(latest, pad_firmware):
                    exe = unquote(urlsplit(url).path.rsplit("/", 1)[-1])[:-4] + ".exe"
                    found.append({**item, "title": "手柄固件", "current": f"{int(pad_firmware[:2])}.{pad_firmware[2:]}",
                                  "run": exe, "args": "-s", "confirm": True, "needsPower": True, "note": "手柄设置会恢复默认"})
            elif title in MSI_DRIVERS:
                hwid = MSI_DRIVERS[title]
                d = _device(drivers, hwid)
                if d and newer(latest, d["version"]):
                    found.append({**item, "hwid": hwid.upper(), "title": title.replace("Driver", "驱动").replace("driver", "驱动"),
                                  "current": d["version"], "kind": "driver",
                                  **({"note": GRAPHICS_NOTE} if title == "Intel Graphics Driver" else {})})
    return found


# ---------------- Intel ----------------

def intel_catalog(url=INTEL_CATALOG):
    # 12-14: one try through the system proxy failed with an SSL EOF; direct first (as the downloads), proxy as the second try
    data, last = None, None
    for opener in (urllib.request.build_opener(urllib.request.ProxyHandler({})), urllib.request.build_opener()):
        try:
            with opener.open(urllib.request.Request(url, headers={"User-Agent": UA}), timeout=60) as r:
                data = r.read()
            break
        except OSError as error:
            last = error
    if data is None:
        raise last
    with zipfile.ZipFile(io.BytesIO(data)) as z:
        return json.loads(z.read("software-configurations.json").decode("utf-8-sig"))


def _clean(name):
    return re.sub(r"\s+", " ", (name or "").replace("®", "").replace("™", "").replace("(R)", "").replace("(TM)", "")).strip()


def intel_updates(catalog, drivers):
    """Intel drivers newer than what this device runs. Same title and hwid as MSI's item for the same device,
    so the two merge into one line (the newer one stays)."""
    best = {}
    for sw in catalog:
        if sw.get("IsBeta"):
            continue
        files = [f for f in sw.get("Files") or [] if f.get("Url", "").lower().endswith(".exe")
                 and urlsplit(f["Url"]).netloc == INTEL_HOST and len(f.get("Hash") or "") == 40
                 and any(o.startswith("windows-11") and o.endswith("-64") for o in f.get("OperatingSystems") or [])]
        if not files:
            continue
        for comp in sw.get("Components") or []:
            if comp.get("DetectionType") != "Default":
                continue
            # Some components carry no version of their own (the NPU driver): the package's version counts.
            version = comp.get("Version") or (sw.get("Version") or "").split(" ")[0]
            for value in comp.get("DetectionValues") or []:
                # "VEN_8086&DEV_E440&SUBSYS_*8086": * stands for any characters
                pattern = re.compile(".*".join(re.escape(part) for part in value.upper().split("*")))
                for d in drivers:
                    hw = d["hwid"].upper()
                    if not pattern.search(hw) or not newer(version, d["version"]):
                        continue
                    msi = next(((t, h) for t, h in MSI_DRIVERS.items() if hw.startswith(h.upper())), None)
                    key = msi[1].upper() if msi else hw.split("&REV_")[0]
                    if key in best and not newer(version, best[key]["latest"]):
                        continue
                    f = files[0]
                    name = f["Url"].rsplit("/", 1)[-1]
                    switch = next((s for p, s in INTEL_SWITCHES if name.startswith(p)), "")
                    if not switch:
                        continue  # no known silent switch: would pop up a wizard
                    options = (sw.get("InstallOptions") or "").strip()
                    title = (msi[0].replace("Driver", "驱动").replace("driver", "驱动") if msi
                             else f"{_clean(d['name'])} {CHINESE.get(comp.get('Category'), '驱动')}")
                    best[key] = {
                        "id": f"intel:{sw['Id']}", "vendor": "intel", "hwid": key, "title": title,
                        "current": d["version"], "latest": version, "date": (sw.get("DisplayReleaseDate") or "")[:10],
                        "url": f["Url"], "size": f.get("Size"), "sha1": f["Hash"],
                        "kind": "exe", "args": " ".join(x for x in (switch, options) if x), "silent": True,
                        **({"note": GRAPHICS_NOTE} if name.startswith("gfx_win_") else {}),
                    }
    return list(best.values())


def _run_elevated(exe, args, timeout):
    """Start exe with "runas" (no prompt on this device: ConsentPromptBehaviorAdmin=0), wait, exit code."""
    from ctypes import wintypes as W

    class ShellExecuteInfo(ctypes.Structure):
        _fields_ = [("cbSize", W.DWORD), ("fMask", ctypes.c_ulong), ("hwnd", W.HWND), ("lpVerb", W.LPCWSTR),
                    ("lpFile", W.LPCWSTR), ("lpParameters", W.LPCWSTR), ("lpDirectory", W.LPCWSTR),
                    ("nShow", ctypes.c_int), ("hInstApp", W.HINSTANCE), ("lpIDList", ctypes.c_void_p),
                    ("lpClass", W.LPCWSTR), ("hkeyClass", W.HKEY), ("dwHotKey", W.DWORD),
                    ("hIconOrMonitor", W.HANDLE), ("hProcess", W.HANDLE)]

    shell32 = ctypes.WinDLL("shell32", use_last_error=True)
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    shell32.ShellExecuteExW.argtypes = [ctypes.POINTER(ShellExecuteInfo)]
    kernel32.WaitForSingleObject.argtypes = [W.HANDLE, W.DWORD]
    kernel32.WaitForSingleObject.restype = W.DWORD
    kernel32.GetExitCodeProcess.argtypes = [W.HANDLE, ctypes.POINTER(W.DWORD)]
    kernel32.CloseHandle.argtypes = [W.HANDLE]
    info = ShellExecuteInfo(cbSize=ctypes.sizeof(ShellExecuteInfo), fMask=0x40 | 0x400,  # NOCLOSEPROCESS | FLAG_NO_UI
                            lpVerb="runas", lpFile=str(exe), lpParameters=subprocess.list2cmdline(args),
                            lpDirectory=str(Path(exe).parent), nShow=0)
    if not shell32.ShellExecuteExW(ctypes.byref(info)) or not info.hProcess:
        raise RuntimeError("没能以管理员身份运行（%d）" % ctypes.get_last_error())
    try:
        if kernel32.WaitForSingleObject(info.hProcess, int(timeout * 1000)) != 0:
            raise RuntimeError("安装程序太久没结束")
        code = W.DWORD()
        kernel32.GetExitCodeProcess(info.hProcess, ctypes.byref(code))
        return code.value
    finally:
        kernel32.CloseHandle(info.hProcess)


SIGNED_INSTALL = INTEL_INSTALLER
HISTORY_KEEP = 300
# Windows Update's daily Defender definitions would bury everything else in the history
HISTORY_NOISE = re.compile(r"^[0-9A-Z]{12}-|KB2267602|Security Intelligence|安全智能更新|Defender Antivirus 反恶意软件平台|Malicious Software Removal|恶意软件删除工具", re.I)


def _safe_id(i):
    return re.sub(r"[^\w.\-]", "-", i)


def _file_name(url):
    name = unquote(urlsplit(url).path.rsplit("/", 1)[-1])
    if not re.fullmatch(r"[\w.\-() ]+\.(exe|zip)", name, re.I):
        raise RuntimeError("安装包文件名不对")
    return name


def _hash_of(item):
    """(algorithm, hex) the package must match: Intel gives SHA1, MSI SHA256."""
    if item.get("sha1"):
        return "sha1", item["sha1"].lower()
    if item.get("sha256"):
        return "sha256", item["sha256"].lower()
    return None, ""


def two_step(item):
    """Drivers download first and install on a second press; BIOS / pad firmware keep the helper's one-step path."""
    return item.get("vendor") == "intel" or (item.get("kind") == "driver" and bool(item.get("sha256")))


def download(item, folder, job, cancel):
    """Download into folder (made fresh), check the hash, leave a .ok marker. Runs in a thread; job gets bytes / total."""
    import hashlib
    name = _file_name(item["url"])
    algo, want = _hash_of(item)
    if not algo:
        raise RuntimeError("官方目录里没有这个安装包的校验值")
    folder.mkdir(parents=True, exist_ok=True)
    for old in folder.iterdir():
        old.unlink(missing_ok=True)
    file, part = folder / name, folder / (name + ".part")
    h = hashlib.new(algo)
    request = urllib.request.Request(item["url"], headers={"User-Agent": UA})
    try:
        # 12-14: the system proxy (as a browser would), direct when that does not connect; at one point direct ran at 5 KB/s
        try:
            r = urllib.request.build_opener().open(request, timeout=30)
        except OSError:
            r = urllib.request.build_opener(urllib.request.ProxyHandler({})).open(request, timeout=30)
        with r, open(part, "wb") as out:
            job["total"] = int(r.headers.get("Content-Length") or item.get("size") or 0)
            while chunk := r.read(1 << 16):  # small reads: the ring moves smoothly and a cancel lands quickly
                if cancel.is_set():
                    raise InterruptedError
                out.write(chunk)
                h.update(chunk)
                job["bytes"] += len(chunk)
        if h.hexdigest() != want:
            raise RuntimeError("下载的文件校验不对，已丢弃")
        os.replace(part, file)
        (folder / (name + ".ok")).write_text(want, encoding="ascii")
        return file
    except BaseException:
        part.unlink(missing_ok=True)
        raise


def downloaded(item, folder):
    """The verified download for item, if one is on disk from before (survives agent restarts)."""
    try:
        name = _file_name(item["url"])
        _, want = _hash_of(item)
        file = folder / name
        if want and file.is_file() and (folder / (name + ".ok")).read_text(encoding="ascii").strip() == want:
            return file
    except (OSError, RuntimeError):
        pass
    return None


def signed_install(item, file, result, dry_run):
    """Hand a verified download to ClawSignedInstall (elevated): Intel .exe with its silent switches, MSI driver .zip via PnPUtil."""
    _, want = _hash_of(item)
    result.unlink(missing_ok=True)
    args = [str(result), str(file), want] + (["--dry"] if dry_run else []) + (item.get("args", "").split() if item.get("vendor") == "intel" else [])
    code = _run_elevated(SIGNED_INSTALL, args, 35 * 60)
    try:
        message = result.read_text(encoding="utf-8", errors="replace").strip()
    except OSError:
        message = ""
    if code == 90001:
        return {"state": "failed", "error": message or "安装没有完成"}
    return {"state": "done", "exitCode": code, **({"dryRun": True} if dry_run else {})}


def live_versions(prefixes):
    """The driver version each device really runs now, read from the device itself (12-14: the helper's list comes
    from WMI's Win32_PnPSignedDriver, which went on showing the old Bluetooth driver for minutes after the swap)."""
    if not prefixes:
        return {}
    quoted = ",".join("'" + p.replace("'", "''") + "'" for p in prefixes)
    # one pass over the devices, one property read for all of them (per-device reads took ~10 s for 20)
    script = (f"$p=@({quoted});$map=@{{}};foreach($e in Get-PnpDevice -PresentOnly){{foreach($h in $e.HardwareID){{foreach($x in $p){{"
              "if(-not $map.ContainsValue($x) -and $h -like ($x+'*')){$map[$e.InstanceId]=$x}}}};"
              "if($map.Count){@(Get-PnpDeviceProperty -InstanceId @($map.Keys) -KeyName DEVPKEY_Device_DriverVersion|"
              "%{[pscustomobject]@{h=$map[$_.InstanceId];v=$_.Data}})|ConvertTo-Json -Compress}")
    out = subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", script],
                         capture_output=True, timeout=60, creationflags=NO_WINDOW)
    raw = out.stdout.decode("utf-8", "replace").strip()
    rows = json.loads(raw) if raw else []
    rows = [rows] if isinstance(rows, dict) else rows
    return {r["h"].upper(): r["v"] for r in rows if r.get("h") and r.get("v")}


def with_live_versions(drivers):
    """drivers (the helper's pnp_drivers) with the versions of the devices we update read live."""
    try:
        live = live_versions(list(MSI_DRIVERS.values()))
    except (OSError, ValueError, subprocess.SubprocessError) as error:
        logging.warning("Live driver versions: %s", error)
        return drivers
    out = []
    for d in drivers:
        hw = d["hwid"].upper()
        v = next((v for p, v in live.items() if hw.startswith(p)), None)
        out.append({**d, "version": v} if v else d)
    return out


def windows_history(limit=100):
    """What Windows Update itself installed (drivers included), newest first."""
    script = ("$s=(New-Object -ComObject Microsoft.Update.Session).CreateUpdateSearcher();$n=$s.GetTotalHistoryCount();"
              f"@($s.QueryHistory(0,[Math]::Min($n,{limit}))|?{{$_.Operation -eq 1 -and $_.Title}}|%{{[pscustomobject]@{{"
              "t=[int64](($_.Date.ToUniversalTime())-[datetime]'1970-01-01').TotalSeconds;title=$_.Title;rc=[int]$_.ResultCode}})"
              "|ConvertTo-Json -Compress")
    out = subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-Command",
                          "[Console]::OutputEncoding=[Text.Encoding]::UTF8;" + script],
                         capture_output=True, timeout=60, creationflags=NO_WINDOW)
    raw = out.stdout.decode("utf-8", "replace").strip()
    rows = json.loads(raw) if raw else []
    rows = [rows] if isinstance(rows, dict) else rows
    found = []
    for r in rows:
        title = re.sub(r"\s+for x64-based Systems|\s+适用于基于 x64 的系统", "", r.get("title") or "").strip()
        if not title or HISTORY_NOISE.search(title) or r.get("rc") == 1:
            continue
        found.append({"t": r.get("t") or 0, "title": title[:80], "source": "windows",
                      "result": "done" if r.get("rc") in (2, 3) else "failed"})
    return found


# ---------------- the update list, downloads and the install queue ----------------

class Updates:
    """Drivers go 下载 → 安装 in two presses (12-14 jinyu): downloads keep their file (checked against the
    official hash) until installed, so a restart in between does not lose them. BIOS / pad firmware keep the
    helper's one-step path behind a confirmation."""

    def __init__(self, call, home, battery, firmware):
        """call: the helper. battery(): (percent, on charger). firmware(): the pad's firmware as the pad reports it ('0419')."""
        self.call, self.battery, self.firmware = call, battery, firmware
        self.profile = Path(home) / "edge-msi-cn"
        self.downloads = Path(home) / "updates-download"
        self.history_path = Path(home) / "updates-history.jsonl"
        self.catalog_path = Path(home) / "msi-cn-catalog.json"
        self.install_lock = asyncio.Lock()
        self.state = {"state": "idle"}
        self.items = []
        self.results = {}  # id → done / restart / tested / failed: …
        self.files = {}    # id → verified download
        self.queue = []    # install queue
        self.active = None
        self.job = None
        self.dl_queue, self.dl_active, self.dl_job, self.dl_cancel, self.dl_task = [], None, None, None, None
        self.install_task = None
        self.check_task = None
        self.watch_task = None
        self.dry_run = False
        self.windows_history, self.history_task = [], None

    # ---- what the page shows ----

    def _phase(self, i):
        if i == self.dl_active:
            return "downloading"
        if i in self.dl_queue:
            return "download-queued"
        if i == self.active:
            # the installer may have finished while the result is still being checked: still 安装中 on the page
            state = (self.job or {}).get("state") or "installing"
            return "installing" if state in ("done", "failed") else state
        if i in self.queue:
            return "queued"
        result = self.results.get(i)
        if result:
            return "failed" if result.startswith("failed") else result
        return "downloaded" if i in self.files else "available"

    def view(self):
        items = []
        for i in self.items:
            phase = self._phase(i["id"])
            row = {**i, "result": self.results.get(i["id"]), "phase": phase, "twoStep": two_step(i), "hasFile": i["id"] in self.files}
            if phase == "downloading" and self.dl_job:
                row.update(bytes=self.dl_job["bytes"], total=self.dl_job["total"])
            items.append(row)
        return {**self.state, "items": items, "active": self.active or self.dl_active, "job": self.job,
                "queued": list(self.queue), "downloading": self.dl_active, "history": self.history()}

    def history(self, limit=60):
        try:
            lines = self.history_path.read_text(encoding="utf-8").splitlines()[-HISTORY_KEEP:]
        except OSError:
            lines = []
        mine = []
        for line in lines:
            try:
                mine.append(json.loads(line))
            except ValueError:
                pass
        rows = sorted(mine + self.windows_history, key=lambda r: r.get("t") or 0, reverse=True)
        return rows[:limit]

    def record(self, title, result, source, current="", latest=""):
        entry = {"t": int(time.time()), "title": title, "from": current, "to": latest, "source": source, "result": result}
        try:
            with open(self.history_path, "a", encoding="utf-8") as f:
                f.write(json.dumps(entry, ensure_ascii=False) + "\n")
        except OSError:
            logging.warning("Could not write update history", exc_info=True)

    def refresh_windows_history(self):
        if self.history_task is None or self.history_task.done():
            self.history_task = asyncio.create_task(self._windows_history())

    async def _windows_history(self):
        try:
            self.windows_history = await asyncio.to_thread(windows_history)
        except Exception as error:
            logging.warning("Windows Update history: %s", error)

    # ---- checking ----

    def check(self):
        if (not self.active and not self.dl_active and not self.install_lock.locked()
                and (self.check_task is None or self.check_task.done())):
            self.check_task = asyncio.create_task(self._check())
        return self.view()

    def _msi_catalog(self):
        bundled = json.loads(MSI_CATALOG.read_text(encoding="utf-8"))
        try:
            cached = json.loads(self.catalog_path.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            cached = {}
        if not isinstance(cached, dict):
            cached = {}
        rows, fallback = {}, False
        for kind in MSI_KINDS:
            try:
                rows[kind] = msi_fetch(kind, self.profile)
                if not rows[kind]:
                    raise RuntimeError("目录没有更新数据")
            except (OSError, ValueError, subprocess.SubprocessError, RuntimeError) as error:
                logging.warning("MSI China %s catalogue: %s", kind, error)
                rows[kind] = cached.get(kind) or bundled[kind]
                fallback = True
        temp = self.catalog_path.with_suffix(".tmp")
        try:
            temp.write_text(json.dumps(rows, ensure_ascii=False), encoding="utf-8")
            os.replace(temp, self.catalog_path)
        except OSError:
            logging.warning("Could not save MSI China catalogue", exc_info=True)
        return rows, fallback

    async def _check(self):
        self.state = {**self.state, "state": "checking"}
        self.refresh_windows_history()
        try:
            drivers = await asyncio.to_thread(with_live_versions, await self.call("pnp_drivers"))
            device = (await self.call("system_read")).get("device") or {}
            if not str(device.get("model", "")).casefold().startswith("claw 8 ex ai+ cg3em"):
                raise RuntimeError("微星中国区目录暂未适配这台设备")
            rows, fallback = await asyncio.to_thread(self._msi_catalog)
            found = msi_updates(rows, drivers, device.get("bios") or "", await self.firmware())
        except (RuntimeError, OSError, ValueError) as error:
            self.state = {"state": "error", "error": str(error)}
            return
        try:
            # After MSI's: on a tie MSI's package stays (it is the one made for this device).
            found += intel_updates(await asyncio.to_thread(intel_catalog), drivers)
        except Exception as error:  # Intel's site is optional: MSI's list still shows
            logging.warning("Intel catalogue: %s", error)
        by_target = {}
        for item in found:
            key = item.get("hwid", item["title"])
            if key not in by_target or newer(item["latest"], by_target[key]["latest"]):
                by_target[key] = item
        self.items = sorted(by_target.values(), key=lambda item: item["title"])
        self.files = {i["id"]: f for i in self.items if two_step(i) and (f := downloaded(i, self.downloads / _safe_id(i["id"])))}
        self._prune_downloads()
        self.state = {"state": "partial" if fallback else "done", "catalogCached": fallback,
                      "checked": time.strftime("%H:%M")}

    def _prune_downloads(self):
        """Downloads for updates no longer listed, or untouched for 7 days, go."""
        keep = {_safe_id(i["id"]) for i in self.items}
        try:
            folders = list(self.downloads.iterdir())
        except OSError:
            return
        for d in folders:
            try:
                if d.is_dir() and (d.name not in keep or time.time() - d.stat().st_mtime > 7 * 86400):
                    for f in d.iterdir():
                        f.unlink(missing_ok=True)
                    d.rmdir()
                elif d.is_file():
                    d.unlink(missing_ok=True)  # the old one-step path left files here
            except OSError:
                pass
        self.files = {i: f for i, f in self.files.items() if f.exists()}

    def _known(self, ids):
        if type(ids) is not list or not ids or not all(type(i) is str for i in ids):
            raise ValueError("要更新的项目格式错误")
        if self.check_task and not self.check_task.done():
            raise RuntimeError("请等检查完成")
        known = {i["id"]: i for i in self.items}
        for i in ids:
            if i not in known:
                raise ValueError("这一项已经不在更新列表里，请重新检查")
        return known

    # ---- downloading ----

    async def download(self, ids):
        async with self.install_lock:
            known = self._known(ids)
            for i in dict.fromkeys(ids):
                if not two_step(known[i]) or i in self.files or i in self.dl_queue or i == self.dl_active or i in self.queue or i == self.active:
                    continue
                self.results.pop(i, None)
                self.dl_queue.append(i)
            if self.dl_active is None and self.dl_queue:
                self._next_download()
            return self.view()

    def _next_download(self):
        import threading
        known = {i["id"]: i for i in self.items}
        while self.dl_queue:
            i = self.dl_queue.pop(0)
            if i in known:
                self.dl_active, self.dl_job, self.dl_cancel = i, {"id": i, "bytes": 0, "total": known[i].get("size") or 0}, threading.Event()
                self.dl_task = asyncio.create_task(self._download(known[i], self.dl_job, self.dl_cancel))
                return
        self.dl_active = self.dl_job = self.dl_cancel = None

    async def _download(self, item, job, cancel):
        i = item["id"]
        logging.info("Update %s download: %s", i, item["url"])
        try:
            self.files[i] = await asyncio.to_thread(download, item, self.downloads / _safe_id(i), job, cancel)
            logging.info("Update %s downloaded", i)
        except InterruptedError:
            logging.info("Update %s download cancelled", i)
        except Exception as error:
            logging.warning("Update %s download failed: %s", i, error)
            self.results[i] = f"failed: {error if isinstance(error, RuntimeError) else '下载中断，检查网络后重试'}"
        async with self.install_lock:
            self._next_download()

    async def cancel_download(self, i):
        async with self.install_lock:
            if i in self.dl_queue:
                self.dl_queue.remove(i)
            elif i == self.dl_active and self.dl_cancel:
                self.dl_cancel.set()
            return self.view()

    # ---- installing ----

    async def install(self, ids, dry_run=False):
        async with self.install_lock:
            if self.active and self.dry_run != (dry_run is True):
                raise RuntimeError("已有另一种安装任务在进行")
            return await self._enqueue(ids, dry_run)

    async def _enqueue(self, ids, dry_run):
        # dry_run: check the package and the signature only (for testing the path without installing)
        known = self._known(ids)
        for i in ids:
            item = known[i]
            if two_step(item) and i not in self.files:
                raise RuntimeError(f"{item['title']}还没下载")
            if item.get("needsPower"):
                percent, charger = self.battery()
                if not charger or (percent or 0) < 30:
                    raise RuntimeError(f"{item['title']}要插着电、电量 30 % 以上才能更新")
        self.dry_run = dry_run is True
        queued = [i for i in dict.fromkeys(ids) if i not in self.queue and i != self.active]
        # 12-13: the Wi-Fi driver drops the network while it installs; anything after it would fail to download
        wifi = MSI_DRIVERS["Intel Wireless LAN Driver"].upper()
        queued.sort(key=lambda i: known[i].get("hwid") == wifi)
        self.queue.extend(queued)
        for i in queued:
            self.results.pop(i, None)
        if self.active is None:
            await self._next()
        if self.active and (self.watch_task is None or self.watch_task.done()):
            self.watch_task = asyncio.create_task(self._watch())
        return self.view()

    async def _next(self):
        known = {i["id"]: i for i in self.items}
        while self.queue:
            i = self.queue.pop(0)
            item = known.get(i)
            if not item:
                continue
            try:
                if item.get("hwid") and not self.dry_run and await self._driver_installed(item):
                    self._finish(item, "done")
                    continue
                if two_step(item):
                    self.job = {"state": "verifying" if self.dry_run else "installing", "id": i}
                    self.install_task = asyncio.create_task(self._signed(item, self.job, self.dry_run))
                else:
                    request = {k: item[k] for k in ("url", "kind", "size", "sha1", "sha256", "run", "args") if item.get(k) is not None}
                    if self.dry_run:
                        request["dryRun"] = True
                    self.job = await self.call("update_start", job=i, **request)
                self.active = i
                logging.info("Update %s install started", i)
                return
            except RuntimeError as e:
                self._finish(item, f"failed: {e}")
        self.active = None

    async def _signed(self, item, job, dry_run):
        file = self.files.get(item["id"])
        try:
            job.update(await asyncio.to_thread(signed_install, item, file, self.downloads / "result.txt", dry_run))
        except Exception as error:
            logging.warning("Update %s install failed", item["id"], exc_info=True)
            job.update({"state": "failed", "error": str(error) or type(error).__name__})

    def _finish(self, item, result):
        i = item["id"]
        self.results[i] = result
        if result == "tested":
            return
        if result in ("done", "restart") or "校验" in result or "签名" in result:
            # installed, or the package itself is bad: the download goes
            file = self.files.pop(i, None)
            if file:
                for f in (file, file.with_name(file.name + ".ok")):
                    f.unlink(missing_ok=True)
        self.record(item["title"], "failed" if result.startswith("failed") else result,
                    item.get("vendor", ""), item.get("current", ""), item.get("latest", ""))

    async def _driver_installed(self, item, wait=0):
        """Is the device on item's version? wait: seconds to keep looking (Windows can take a moment to switch)."""
        deadline = time.monotonic() + wait
        while True:
            device = _device(await asyncio.to_thread(with_live_versions, await self.call("pnp_drivers")), item["hwid"])
            if device and (device["version"] == item["latest"] or newer(device["version"], item["latest"])):
                return True
            if time.monotonic() >= deadline:
                return False
            await asyncio.sleep(3)

    async def _result(self, item, job):
        code = job.get("exitCode")
        finished = job["state"] == "done"
        if finished and job.get("dryRun"):
            return "tested"
        if finished and code in (3010, 1641):
            return "restart"
        if item.get("hwid") and finished:
            # PnPUtil can stage an INF without binding it, or apply the target before a
            # second INF returns an error. Check the version Windows is actually using.
            try:
                if await self._driver_installed(item, wait=20):
                    return "done"
            except RuntimeError as error:
                return f"failed: 无法确认驱动版本（{error}）"
            if code in (0, 259):
                return "failed: 装完了，但 Windows 还在用旧版本（可能要重启）"
        elif finished and code == 0:
            return "done"
        return f"failed: {job.get('error') or f'安装程序返回 {code}'}"

    async def _watch(self):
        while self.active:
            await asyncio.sleep(1.5)
            async with self.install_lock:
                item = next((item for item in self.items if item["id"] == self.active), None)
                if item and not two_step(item):
                    try:
                        self.job = await self.call("update_status")
                    except RuntimeError:
                        continue
                if item is None or self.job.get("state") in ("done", "failed"):
                    if item:
                        result = await self._result(item, self.job)
                        self._finish(item, result)
                        logging.info("Update %s ended: %s", self.active, result)
                    await self._next()
        self.check()  # versions moved: the list follows (also reloads Windows Update history)
