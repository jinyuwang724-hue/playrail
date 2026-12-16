"""The control centre's 系统 page: battery and power-plan settings, wake devices, versions,
start-up, and the toolbox's own settings (backup, restore, defaults, log export).

Hardware and power-plan reads and writes go through the elevated ClawPower helper (call);
the slow lookups (Windows Update, the widget package) run once in the background and are cached,
so opening the page never waits on them."""
import asyncio
import json
import os
from pathlib import Path
import subprocess
import time
import winreg
import zipfile
import importlib.util

_updates_spec = importlib.util.spec_from_file_location("claw_toolbox_updates", Path(__file__).with_name("claw_updates.py"))
_updates_module = importlib.util.module_from_spec(_updates_spec)
_updates_spec.loader.exec_module(_updates_module)
_animation_spec = importlib.util.spec_from_file_location("claw_sleep_animation", Path(__file__).with_name("claw_sleep_animation.py"))
_animation = importlib.util.module_from_spec(_animation_spec)
_animation_spec.loader.exec_module(_animation)

TASK = "\\ClawToolbox\\Agent"
HOME = Path(os.environ.get("LOCALAPPDATA", ".")) / "ClawToolbox"
BACKUPS = Path(os.environ.get("USERPROFILE", ".")) / "Documents" / "ClawToolbox 备份"
# What "the toolbox's settings" means for backup, restore and defaults. Hardware restore journals
# (power-backup, fan-backup, restore.json, osd-*-backup, gamepad.json originals, hidhide-journal)
# are never touched: they are what puts the machine back the way it was.
CONFIG = ("settings.json", "power.json", "magpie.json", "magpie-games.json", "magpie-game-meta.json", "magpie-presets.json", "lossless.json", "rumble.json", "scaling.json",
          "input-layer/settings.json", "input-layer/layouts")
CHARGE_STEPS = (0, 60, 80, 90)
HIBERNATE_STEPS = (0, 1800, 3600, 10800)
DISPLAY_STEPS = (180, 300, 600, 1800)
UPDATE_CACHE = 6 * 3600
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)


def _run(args, timeout=20):
    return subprocess.run(args, capture_output=True, creationflags=NO_WINDOW, timeout=timeout)


def _powershell(script, timeout=180):
    out = _run(["powershell", "-NoProfile", "-NonInteractive", "-Command",
                "[Console]::OutputEncoding=[Text.Encoding]::UTF8;" + script], timeout)
    if out.returncode != 0:
        raise RuntimeError(out.stderr.decode("utf-8", "replace").strip()[:200] or "PowerShell 失败")
    return out.stdout.decode("utf-8", "replace").strip()


def show_desktop():
    _powershell(r"""
$ErrorActionPreference = 'Stop'
$gameBar = [Windows.Gaming.UI.GameBar,Windows.Gaming.UI,ContentType=WindowsRuntime]
if ($gameBar::IsInputRedirected) {
    $keys = New-Object -ComObject WScript.Shell
    for ($attempt = 0; $attempt -lt 3 -and $gameBar::IsInputRedirected; $attempt++) {
        $keys.SendKeys('{ESC}')
        Start-Sleep -Milliseconds 180
    }
    if ($gameBar::IsInputRedirected) { throw 'Xbox Game Bar 仍在前台' }
}
$shell = New-Object -ComObject Shell.Application
$shell.MinimizeAll()
""", timeout=5)


def _config_files(data):
    for name in CONFIG:
        path = data / name
        if path.is_dir():
            yield from (p for p in path.rglob("*.json") if p.is_file())
        elif path.is_file():
            yield path


def _short_title(title):
    """「2026-10 Cumulative Update for Windows 11 Version 25H2 for x64-based Systems (KB5066835)」→ 去掉 KB 号和平台尾巴。"""
    import re
    title = re.sub(r"\s*\(KB\d+\)", "", title)
    title = re.sub(r"\s+for x64-based Systems|\s+适用于基于 x64 的系统", "", title)
    return title.strip()[:60]


class SystemControl:
    def __init__(self, call, data, root, battery):
        """call: the helper's command call. battery(): (percent, on charger) from the power module."""
        self.call, self.data, self.root, self.battery = call, Path(data), Path(root), battery
        self.wake_path = self.data / "wake-restore.json"
        self.charge_path = self.data / "charge-limit-backup.json"
        self.vendor = _updates_module.Updates(call, HOME, battery, self._pad_firmware)
        self.gamepad_firmware = None
        self.autostart, self.autostart_at = None, 0.0
        self.updates = {"state": "idle"}  # idle / checking / done / error
        self.updates_at = 0.0
        self.widget_version = None
        self.lookup_task = None
        self.wu_job, self.wu_task = None, None
        self.firmware = None
        self.restart_requested = False
        self.samples = []  # (time, remaining mWh) for the charge / discharge rate when the firmware gives none

    # ---------------- reading ----------------

    async def view(self, gamepad_firmware=None):
        system = await self.call("system_read")
        animation = await _animation.view()
        power = system.get("power")
        if isinstance(power, dict):
            if power.get("buttonAc") == "nothing" and animation.get("effectiveButtonAc"):
                power["buttonAc"] = animation["effectiveButtonAc"]
            if power.get("buttonDc") == "nothing" and animation.get("effectiveButtonDc"):
                power["buttonDc"] = animation["effectiveButtonDc"]
        try:
            stats = await self.call("stats")
        except RuntimeError:
            stats = {}
        percent, charger = self.battery()
        live = {"percent": percent, "charger": charger, "watts": stats.get("batteryW"),
                "minutes": stats.get("batteryMinutes"), "chargeMinutes": stats.get("chargeMinutes")}
        remaining, full = stats.get("batteryRemaining"), stats.get("batteryFull")
        if not live["watts"] and remaining:
            rate = self._rate(remaining, charger)
            if rate is not None:
                live["watts"] = round(rate, 1)
                if rate < -0.3:
                    live["minutes"] = round(remaining / 1000 / -rate * 60)
                elif rate > 0.3 and full:
                    live["chargeMinutes"] = round(max(0, full - remaining) / 1000 / rate * 60)
        cap = ((system.get("chargeLimit") or {}).get("percent") or 100) / 100
        if charger and remaining and full and (live["watts"] or 0) > 0.3:  # charging stops at the limit, not at full
            live["chargeMinutes"] = round(max(0, full * cap - remaining) / 1000 / live["watts"] * 60)
        battery = {**(system.get("battery") or {}), **live}
        wake_restore = self._wake_restore()
        if gamepad_firmware:
            self.gamepad_firmware = gamepad_firmware
        await self._pad_firmware()
        if self.lookup_task is None or (self.lookup_task.done() and time.monotonic() - self.updates_at > UPDATE_CACHE):
            self.lookup_task = asyncio.create_task(self._lookups())
        if self.vendor.state.get("state") == "idle":
            self.vendor.check()  # first open: look for driver / BIOS updates in the background
        if time.monotonic() - self.autostart_at > 30:
            self.autostart, self.autostart_at = await asyncio.to_thread(self._autostart), time.monotonic()
        version = json.loads((self.root / "plugin.json").read_text(encoding="utf-8"))["version"]
        return {
            "battery": battery, "batteryError": system.get("batteryError"),
            "chargeLimit": system.get("chargeLimit"), "chargeLimitError": system.get("chargeLimitError"),
            "power": system.get("power"), "powerError": system.get("powerError"),
            "powerAnimation": animation,
            "wakeArmed": system.get("wakeArmed"), "wakeLocked": system.get("wakeArmed") == [],
            "wakeRestore": wake_restore, "wakeError": system.get("wakeError"),
            "device": system.get("device") or {},
            "versions": {"backend": version, "widget": self.widget_version, "padFirmware": self.firmware},
            "updates": {**self.updates, "job": self.wu_job},
            "vendorUpdates": self.vendor.view(),
            "autostart": self.autostart,
            "homeApp": self._home_app(),
            "backups": self._backups(),
        }

    async def _pad_firmware(self):
        """The pad's firmware ('0419'), read once; the pad may be busy, then the next call tries again."""
        if not self.firmware and self.gamepad_firmware:
            try:
                self.firmware = (await self.gamepad_firmware()).get("firmware")
            except Exception:
                pass
        return self.firmware

    def _rate(self, remaining, charger):
        now = time.monotonic()
        if self.samples and self.samples[-1][2] != charger:
            self.samples = []
        # A sample at least every 5 s even when the reading has not moved, so the window never empties.
        if not self.samples or self.samples[-1][1] != remaining or now - self.samples[-1][0] > 5:
            self.samples.append((now, remaining, charger))
        self.samples = [s for s in self.samples if now - s[0] <= 180] or [(now, remaining, charger)]
        (t0, r0, _), (t1, r1, _) = self.samples[0], self.samples[-1]
        return None if t1 - t0 < 15 or r1 == r0 else (r1 - r0) / 1000 / ((t1 - t0) / 3600)

    async def _lookups(self):
        """Windows Update and the widget's package version: both take seconds, so off the page's path."""
        self.updates = {**self.updates, "state": "checking"}
        try:
            self.widget_version = await asyncio.to_thread(_powershell,
                "(Get-AppxPackage ClawToolbox.GameBarWidget).Version", 60) or None
        except Exception:
            self.widget_version = None
        try:
            raw = await asyncio.to_thread(_powershell,
                "$q=(New-Object -ComObject Microsoft.Update.Session).CreateUpdateSearcher();$q.Online=$true;"
                "$r=$q.Search(\"IsInstalled=0 and IsHidden=0 and Type='Software'\");"
                "@($r.Updates|%{[pscustomobject]@{id=$_.Identity.UpdateID;title=$_.Title;kb=($_.KBArticleIDs -join ',');"
                "size=[int64]$_.MaxDownloadSize;reboot=[int]$_.InstallationBehavior.RebootBehavior}})|ConvertTo-Json -Compress")
            found = json.loads(raw) if raw else []
            found = [found] if isinstance(found, dict) else found
            items = [{"id": u["id"], "title": _short_title(u.get("title") or ""), "kb": u.get("kb") or "",
                      "size": u.get("size") or 0, "reboot": bool(u.get("reboot"))} for u in found if u.get("id")]
            self.updates = {"state": "done", "count": len(items), "items": items, "checked": time.strftime("%H:%M")}
        except Exception as e:
            self.updates = {"state": "error", "error": str(e)[:120] or "检查失败"}
        self.updates_at = time.monotonic()

    async def install_windows(self, ids):
        """装选中的 Windows 更新（提权 helper 走 Windows 更新自己的接口），装完重新检查。"""
        if type(ids) is not list or not ids or not all(type(i) is str for i in ids):
            raise ValueError("要安装的 Windows 更新格式错误")
        known = {u["id"] for u in self.updates.get("items") or []}
        if any(i not in known for i in ids):
            raise ValueError("这一项已经不在待装列表里，请重新检查")
        self.wu_job = await self.call("wu_start", ids=ids)
        if self.wu_task is None or self.wu_task.done():
            self.wu_task = asyncio.create_task(self._watch_windows())
        return self.updates

    async def _watch_windows(self):
        while True:
            await asyncio.sleep(2)
            try:
                self.wu_job = await self.call("wu_status")
            except RuntimeError:
                continue
            if self.wu_job.get("state") in ("done", "failed", "idle"):
                break
        # 12-14: 更新记录 reads Windows Update's own history for these (no second copy of our own)
        self.vendor.refresh_windows_history()
        await self._lookups()

    def check_updates(self):
        if self.lookup_task is None or self.lookup_task.done():
            self.lookup_task = asyncio.create_task(self._lookups())
        return self.updates

    @staticmethod
    def _autostart():
        try:
            out = _run(["schtasks", "/query", "/tn", TASK, "/xml"], 10)
        except (OSError, subprocess.SubprocessError):
            return None
        if out.returncode != 0:
            return None
        xml = out.stdout.decode("utf-16", "replace") if out.stdout[:2] in (b"\xff\xfe", b"\xfe\xff") else out.stdout.decode("utf-8", "replace")
        settings = xml.split("<Settings>", 1)[-1].split("</Settings>", 1)[0]
        return "<Enabled>false</Enabled>" not in settings

    @staticmethod
    def _home_app():
        for hive in (winreg.HKEY_CURRENT_USER, winreg.HKEY_LOCAL_MACHINE):
            try:
                with winreg.OpenKey(hive, r"Software\Microsoft\Windows\CurrentVersion\GamingConfiguration") as key:
                    return winreg.QueryValueEx(key, "GamingHomeApp")[0]
            except OSError:
                continue
        return None

    def _wake_restore(self):
        try:
            return json.loads(self.wake_path.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            return []

    @staticmethod
    def _backups():
        try:
            files = sorted(BACKUPS.glob("claw-settings-*.zip"), key=lambda p: p.stat().st_mtime, reverse=True)
        except OSError:
            return []
        return [{"name": p.name, "time": time.strftime("%Y-%m-%d %H:%M", time.localtime(p.stat().st_mtime))} for p in files[:20]]

    # ---------------- power plan ----------------

    async def set_power_button(self, action):
        if action not in ("sleep", "hibernate", "shutdown"):
            raise ValueError("不支持的电源键动作")
        state = await _animation.view()
        if state.get("available"):
            await _animation.set_action(action)
        else:
            await self.call("power_button_set", action=action)

    async def set_sleep_animation(self, enabled):
        await _animation.set_enabled("suspend", enabled)

    async def set_wake_animation(self, enabled):
        await _animation.set_enabled("resume", enabled)

    async def set_enhanced_sleep(self, enabled):
        await _animation.set_enabled("enhanced", enabled)

    async def set_sleep_games(self, enabled):
        await _animation.set_enabled("sleep_games", enabled)

    async def set_sleep_fingerprint(self, enabled):
        await _animation.set_enabled("sleep_fingerprint", enabled)

    async def set_hibernate_after(self, seconds):
        if seconds not in HIBERNATE_STEPS:
            raise ValueError("不支持的休眠时间")
        await self.call("hibernate_after_set", seconds=seconds)

    async def set_display_off(self, seconds):
        if seconds not in DISPLAY_STEPS:
            raise ValueError("不支持的关屏时间")
        await self.call("display_off_set", seconds=seconds)

    async def set_charge_limit(self, percent):
        """0 = off. The byte from before our first change is kept, and "off" writes exactly that back."""
        if percent not in CHARGE_STEPS:
            raise ValueError("不支持的充电上限")
        try:
            original = json.loads(self.charge_path.read_text(encoding="utf-8"))["raw"]
        except (OSError, ValueError, KeyError):
            original = None
        if percent == 0 and original is None:
            original = 0x80  # the factory byte on this Claw: no limit
        result = await self.call("charge_limit_set", percent=percent, off=original if original is not None else 0x80)
        if original is None and result.get("chargeLimitBefore") is not None:
            before = result["chargeLimitBefore"]
            # Never remember an active limit as "off".
            if not (before & 0x80 and (before & 0x7F) >= 20):
                self.charge_path.write_text(json.dumps({"raw": before}), encoding="utf-8")

    async def set_wake_lock(self, locked):
        if type(locked) is not bool:
            raise ValueError("唤醒开关格式错误")
        if locked:
            result = await self.call("wake_set", lock=True, restore=[])
            names = sorted(set(self._wake_restore()) | set(result.get("changed") or []))
            self.wake_path.write_text(json.dumps(names, ensure_ascii=False), encoding="utf-8")
        else:
            names = self._wake_restore()
            if not names:
                raise RuntimeError("没有记录被关掉的唤醒设备，需要在设备管理器里逐个打开")
            await self.call("wake_set", lock=False, restore=names)
            self.wake_path.unlink(missing_ok=True)

    # ---------------- start-up ----------------

    async def set_autostart(self, enabled):
        if type(enabled) is not bool:
            raise ValueError("开关格式错误")
        args = ["/change", "/tn", TASK, "/enable" if enabled else "/disable"]
        out = await asyncio.to_thread(_run, ["schtasks", *args])
        if out.returncode != 0:
            # 12-15 巡检：登录任务是安装时以管理员建的，后台自己（不提权）改它会「拒绝访问」；照「禁用第三方软件」的办法提权再改
            spec = importlib.util.spec_from_file_location("claw_toolbox_settings_elevate", Path(__file__).with_name("claw_settings.py"))
            settings = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(settings)
            _run_elevated = settings._run_elevated
            code = await asyncio.to_thread(_run_elevated, "schtasks.exe", args)
            if code != 0:
                raise RuntimeError(out.stderr.decode("mbcs", "replace").strip() or "改不了登录任务")
        self.autostart_at = 0.0

    # ---------------- settings: backup, restore, defaults, logs ----------------

    def backup(self, tag=""):
        BACKUPS.mkdir(parents=True, exist_ok=True)
        path = BACKUPS / f"claw-settings-{time.strftime('%Y%m%d-%H%M%S')}{tag}.zip"
        with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as z:
            for file in _config_files(self.data):
                z.write(file, file.relative_to(self.data).as_posix())
        return {"name": path.name, "path": str(path)}

    def restore(self, name):
        path = BACKUPS / name
        if type(name) is not str or "/" in name or "\\" in name or not name.startswith("claw-settings-") or not path.is_file():
            raise ValueError("找不到这份备份")
        allowed = set(CONFIG)
        with zipfile.ZipFile(path) as z:
            members = [m for m in z.namelist() if not m.endswith("/")]
            for m in members:
                if ".." in m.split("/") or not (m in allowed or any(m.startswith(c + "/") for c in allowed)):
                    raise ValueError("备份文件里有不认识的内容，没有还原")
            self.backup("-还原前")
            for m in members:
                target = self.data / m
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_bytes(z.read(m))
        self.restart()
        return {"restored": name}

    def reset(self):
        saved = self.backup("-恢复默认前")
        for file in list(_config_files(self.data)):
            file.unlink()
        self.restart()
        return {"backup": saved["name"]}

    def restart(self):
        """The agent restarts so every part reloads its settings. The new copy is started right away,
        detached; it waits on the single-instance mutex until this one has put the hardware back and let go.
        (The sign-in task cannot do it: while this copy still runs it refuses to start a second one.)"""
        current = json.loads((HOME / "current.json").read_text(encoding="utf-8"))
        flags = subprocess.DETACHED_PROCESS | subprocess.CREATE_NEW_PROCESS_GROUP | NO_WINDOW
        start = lambda extra: subprocess.Popen([current["python"], current["agent"]], cwd=str(Path(current["agent"]).parent),
                                               creationflags=flags | extra, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                                               stderr=subprocess.DEVNULL, close_fds=True)
        try:
            start(subprocess.CREATE_BREAKAWAY_FROM_JOB)
        except PermissionError:
            # 12-15 巡检：登录任务的作业不许子进程脱离（WinError 5）；那就留在作业里，任务结束时作业里的进程不会被结束
            start(0)
        self.restart_requested = True

    def export_logs(self):
        desktop = Path(os.environ.get("USERPROFILE", ".")) / "Desktop"
        path = desktop / f"工具箱日志-{time.strftime('%Y%m%d-%H%M%S')}.zip"
        library = Path(os.environ.get("LOCALAPPDATA", ".")) / "Packages"
        with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as z:
            for file in (HOME / "logs").glob("*.log*"):
                z.write(file, "agent/" + file.name)
            for file in library.glob("ClawToolbox.Library_*/LocalCache/logs/*.log"):
                z.write(file, "library/" + file.name)
            for file in self.data.glob("events.jsonl"):
                z.write(file, "agent/" + file.name)
        return {"path": str(path), "name": path.name}
