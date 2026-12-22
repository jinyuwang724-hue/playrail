"""Turn a detection result into an install plan tuned for the Claw's Arc B390
(Xe3 iGPU, XMX): which proxy DLL name, which files, which OptiScaler.ini values."""
import os

from . import compat as compat_mod

PROXY_ORDER = ("dxgi.dll", "winmm.dll", "version.dll", "dbghelp.dll", "wininet.dll", "winhttp.dll")
INPUT_ORDER = ("DLSS", "FSR3.1", "XeSS", "FSR3", "FSR2")

# Upscaler ini values per channel. stable = OptiScaler 0.9.5, nightly = v10 pre-release.
UPSCALER = {
    "stable": {
        "xess": {"Dx12Upscaler": "xess", "Dx11Upscaler": "xess", "VulkanUpscaler": "xess"},
        "fsr4": {"Dx12Upscaler": "fsr31", "Dx11Upscaler": "fsr31_12", "VulkanUpscaler": "fsr31_12"},
    },
    "nightly": {
        "xess": {"Dx12Upscaler": "xess", "Dx11Upscaler": "xess", "VulkanUpscaler": "xess"},
        "fsr4": {"Dx12Upscaler": "ffx", "Dx11Upscaler": "ffx_12", "VulkanUpscaler": "ffx_12"},
    },
}
# FSR4 on an Intel GPU only runs as the INT8 "Lite" model and must be forced.
FSR4_LITE = {
    "stable": {"FSR": {"Fsr4Update": "true", "Fsr4ForceEnableInt8": "3"}},
    "nightly": {"FSR": {"Fsr4Update": "true", "Fsr4GpuSupport": "4", "Fsr4Model": "3"}},
}


def choose_proxy(scan, hints, existing):
    """``existing`` = lower-case file names already in the exe folder that are not ours."""
    api = set(scan.get("api") or [])
    wanted = [d for d in hints if d in PROXY_ORDER]
    if "vulkan" in api and not api & {"dx11", "dx12"}:
        wanted += ["winmm.dll", "version.dll"]
    wanted += list(PROXY_ORDER)
    for name in dict.fromkeys(wanted):
        if name not in existing:
            return name, name in hints
    return None, False


# Games whose anti-cheat is only needed online: Steam starts them through the
# anti-cheat launcher, but the game exe itself runs offline without it.
# appid: (exe name, note). Online play is unavailable while patched.
OFFLINE_LAUNCH = {
    1245620: ("eldenring.exe", "Elden Ring: 直接启动 eldenring.exe = 离线模式, 不加载 EAC"),
    1888160: ("armoredcore6.exe", "Armored Core VI: 直接启动 armoredcore6.exe = 离线模式, 不加载 EAC"),
}


def risk_of(scan, entry):
    """Anti-cheat / online risk. Never blocks; the frontend asks once."""
    risks = []
    offline = OFFLINE_LAUNCH.get(scan.get("appid")) if scan.get("appid") else None
    for ac in scan.get("anti_cheat") or []:
        risks.append({"type": "anti_cheat", "name": ac, "mode": "offline" if offline else "online",
                      "note": "补丁期间只能离线玩" if offline else
                              "反作弊可能拦下 OptiScaler 的 DLL, 或把账号标记为异常"})
    if entry and entry["online"]:
        risks.append({"type": "online", "name": "网络游戏", "mode": "online",
                      "note": "兼容表标注网络游戏, 后果自负"})
    return risks, offline


def make_plan(scan, channel="stable", profile="xess", fg="auto", compat_entries=None, runtime=None,
              existing=None, force=False, ratio=None):
    plan = {"key": scan["key"], "name": scan["name"], "channel": channel, "profile": profile,
            "exe": scan.get("exe"), "exe_dir": scan.get("exe_dir"), "status": "ready", "reasons": [],
            "notes": []}
    entry = compat_mod.match(scan["name"], compat_entries or []) if compat_entries is not None else None
    plan["compat"] = {k: entry[k] for k in ("name", "status", "inputs", "optipatcher", "notes", "dlls", "ini",
                                            "online", "needs_mod")} if entry else None

    risks, offline = risk_of(scan, entry)
    plan["risk"] = risks
    if offline and scan.get("exe_dir"):
        exe = os.path.join(scan["exe_dir"], offline[0])
        if os.path.exists(exe):
            # steam_appid.txt lets the exe start without going through Steam's AC launcher.
            plan["launch"] = {"exe": exe, "args": "", "offline": True, "steam_appid": scan["appid"]}
            plan["notes"].append(offline[1] + "; 打补丁期间不能联机")
    block = []
    if entry and entry["status"] == "not_working":
        block.append("兼容表标注不可用")
    if scan.get("exe32"):
        block.append("32 位游戏, OptiScaler 只支持 64 位")
    elif not scan.get("exe"):
        block.append("找不到游戏主程序")
    if scan.get("foreign_optiscaler"):
        block.append("游戏目录里已经有别人装的 OptiScaler, 不动它")
    if block and not force:
        plan.update(status="blocked", reasons=block)
        return plan

    inputs = [i for i in INPUT_ORDER if i in (scan.get("inputs") or [])]
    if not inputs:
        if entry and entry["needs_mod"]:
            plan.update(status="needs_mod", reasons=["需要先装社区 mod: " + entry["notes"][:160]])
        else:
            reason = "没有 DLSS 2+/FSR2+/XeSS 接口"
            if "DLSS1" in (scan.get("features") or []):
                reason += " (只有 DLSS 1, OptiScaler 不支持)"
            plan.update(status="unsupported", reasons=[reason])
        if not force:
            return plan
        plan.update(status="ready", reasons=[])  # forced (testing): load OptiScaler anyway
        inputs = ["DLSS"]

    api = set(scan.get("api") or [])
    loaded = (runtime or {}).get("api")
    if loaded:
        api = set(loaded)  # what the game really loaded beats the import table
        plan["notes"].append("API 按实际运行记录: " + "/".join(sorted(api)))
    if fg == "xefg" and "Unity" in (scan.get("engine") or []) and "dx12" not in api:
        # XeFG is DX12-only; Unity players can be switched with -force-d3d12 (works only
        # if the build ships its DX12 renderer: the watcher then records api=dx12).
        api = {"dx12"}
        plan["launch"] = {"exe": scan["exe"], "args": "-force-d3d12", "offline": False,
                          "steam_appid": scan.get("appid")}
        plan["notes"].append("Unity 游戏强制 DX12 启动 (-force-d3d12) 以启用 XeFG; 实验性: "
                             "没打包 DX12 着色器的游戏会黑屏 (无限机兵 HDRP 就是这样), 需人工确认")
        plan["experimental"] = True
    plan["api"] = sorted(api)
    main = inputs[0]
    plan["input"] = main
    xess_ver = (scan.get("versions") or {}).get("XeSS", "")
    native_xess = "XeSS" in inputs and xess_ver[:1].isdigit() and int(xess_ver.split(".")[0]) >= 2
    if native_xess and profile == "xess" and not force:
        # Measured on the B390 (Cyberpunk 2077, 2026-12-16): the game's own XeSS 2
        # (+ its own XeFG) beat OptiScaler's DLSS->XeSS path. Nothing to install.
        plan.update(status="native", reasons=[f"游戏原生 XeSS {xess_ver}" +
                    (" + XeFG" if "XeFG" in (scan.get("features") or []) else "") +
                    ", 在 B390 上直接用游戏自带的更快; 想用 FSR4 再装"])
        return plan

    existing = set(existing or ())
    proxy, from_compat = choose_proxy(scan, (entry or {}).get("dlls", []) if entry else [], existing)
    if not proxy:
        plan.update(status="blocked", reasons=["游戏目录里 dxgi/winmm/version 等代理名都被别的 mod 占用"])
        return plan
    plan["proxy"] = proxy
    plan["proxy_source"] = "compat" if from_compat else "api"

    ini = {"Upscalers": dict(UPSCALER[channel][profile]),
           "Log": {"LogToFile": "true", "LogLevel": "2"},
           "Spoofing": {}, "FrameGen": {}, "Plugins": {}}
    if profile == "fsr4":
        for section, values in FSR4_LITE[channel].items():
            ini.setdefault(section, {}).update(values)
        if os.environ.get("CLAW_UPSCALE_WATERMARK"):  # tests: prove FSR4 is really running
            ini["FSR"]["Fsr4EnableWatermark"] = "true"
    dlss_input = main == "DLSS"
    # Spoofing as an NVIDIA GPU is what makes a DLSS-only game offer DLSS on Intel.
    ini["Spoofing"]["Dxgi"] = "true" if dlss_input else "false"
    need_fakenvapi = dlss_input

    feats = set(scan.get("features") or [])
    fg_mode = "off"
    if fg != "off" and "dx12" in api:
        if "DLSSG" in feats and dlss_input:
            fg_mode = "dlssg->xefg"
            ini["FrameGen"].update({"FGInput": "dlssg", "FGOutput": "xefg"})
            if channel == "stable":
                ini["FrameGen"]["Enabled"] = "true"
        elif "FSRFG" in feats and main in ("FSR3.1", "FSR3"):
            fg_mode = "fsrfg->xefg"
            ini["FrameGen"].update({"FGInput": "fsrfg", "FGOutput": "xefg", "Enabled": "true"})
        elif "XeFG" in feats:
            fg_mode = "native-xefg"
        elif fg == "xefg":
            # Game has no FG of its own: OptiFG = frames from the upscaler's inputs,
            # output through XeFG. UI may smear without Hudfix (OptiScaler's caveat).
            fg_mode = "optifg->xefg"
            ini["FrameGen"].update({"FGInput": "upscaler", "FGOutput": "xefg", "Enabled": "true"})
    if fg_mode.endswith("xefg"):
        need_fakenvapi = True  # XeFG output wants fakenvapi for XeLL
    plan["fg"] = fg_mode
    plan["fakenvapi"] = need_fakenvapi and channel == "stable"
    if channel == "nightly":
        ini.setdefault("fakenvapi", {})["UseFakenvapi"] = "true" if need_fakenvapi else "false"

    if ratio:
        # Force the internal render scale (e.g. a game that only offers DLAA).
        ini["UpscaleRatio"] = {"UpscaleRatioOverrideEnabled": "true", "UpscaleRatioOverrideValue": f"{float(ratio):g}"}
        plan["ratio"] = float(ratio)
    plan["optipatcher"] = bool(entry and entry["optipatcher"])
    if plan["optipatcher"]:
        ini["Plugins"]["LoadAsiPlugins"] = "true"
    if entry and entry["ini"]:
        plan["notes"].append("兼容表建议: " + ", ".join(f"{k}={v}" for k, v in entry["ini"].items()))
        plan["compat_ini"] = dict(entry["ini"])
    plan["ini"] = {k: v for k, v in ini.items() if v}
    return plan


def existing_names(exe_dir, placed=()):
    placed = {os.path.normcase(p) for p in placed}
    try:
        return {e.name.lower() for e in os.scandir(exe_dir)
                if e.is_file() and os.path.normcase(e.path) not in placed}
    except OSError:
        return set()
