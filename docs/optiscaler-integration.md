# OptiScaler integration — phase 1 (backend only)

Module: `plugin/claw_upscale/` (own code; OptiScaler/fakenvapi/OptiPatcher are downloaded at run time from official GitHub releases, sha256 checked against GitHub's published digest, extracted with Windows' own `tar.exe`).
State: `%LOCALAPPDATA%\ClawToolbox\data\optiscaler\`.

CLI (bundled runtime): `python -m claw_upscale scan|plan|apply|rollback|check|verify|watch|components|compat <game>`
Options: `--channel stable|nightly` (0.9.5 / v10 pre1), `--profile xess|fsr4` (FSR4 = forced INT8 Lite), `--fg auto|off`, `--force`.

## Pieces
- games.py: Steam appmanifests (all library folders) + library local-games.json.
- detect.py: real exe (scores Shipping/Binaries/graphics imports, drops launchers/helpers), SDK DLLs + versions (DLSS/DLSSG/DLSSD/Streamline/XeSS/XeFG/XeLL/FSR2/3/3.1/FSR-FG), API from PE import + delay-import tables + Agility folder, anti-cheat files, 32-bit exes, someone else's OptiScaler already present, DLSS 1.x (not an input).
- compat.py: wiki Compatibility-List.md cached 24 h; name match; DLL hint, ini hints in backticks, "online game" -> blocked, "requires mod".
- plan.py: blocked / needs_mod / unsupported / ready. Input priority DLSS > FSR3.1 > XeSS > FSR3 > FSR2. DLSS input -> Dxgi spoofing + fakenvapi; otherwise Dxgi=false. Proxy: compat hint, else dxgi.dll (winmm for Vulkan), skipping names already taken by other mods. FG: DLSSG -> XeFG, FSR-FG -> XeFG (DX12 only). Logs on (LogLevel 2).
- install.py: manifest + backup of every overwritten file, marker `claw-optiscaler.json`, idempotent re-apply, pre-launch check/repair after game updates, rollback that removes runtime logs and compares the folder with the pre-install listing.
- runtime.py: Watcher (process names every 4 s, modules of game processes), OptiScaler.log verdict, WER crash -> auto rollback + mark incompatible. Not yet hooked into the agent.

## Scan result on the device (2026-12-16, 71 games)
- ready: Cyberpunk 2077 (DLSS 310.9, DLSSG, XeSS 2.0.1, XeFG, FSR3.1) -> dxgi.dll, DLSS input, DLSSG->XeFG
- needs_mod: Persona 3 Reload (compat list: needs P3R Enhanced mod)
- blocked: ELDEN RING (EAC), Arknights Endfield (online), 几度相逢若初见 (32-bit, already has a foreign OptiScaler), ~45 32-bit VNs
- unsupported: Monster Hunter: World (DLSS 1 only), 14 VNs without inputs

## Verified on Cyberpunk 2077 (0.9.5, xess profile)
- apply: 16 files, 6 game DLLs backed up (libxess*, libxell, amd FFX upscaler/FG).
- launch: log shows OptiScaler 0.9.5 loaded as dxgi.dll, Arc B390 spoofed, fakenvapi initialised, FSR4 model hooks incl. INT8 Lite, XeFG swapchain created and activated (menu: "Depth or Velocity is not ready" until gameplay).
- rollback: clean; bin\x64 byte-identical (82 files sha256) to before.

## Not done yet / known issues
- In-game upscaler creation, FPS (XeSS vs FSR4 Lite, XeFG) not measured: needs a save loaded / benchmark run (screen access) — PresentMon run failed (no csv, ETW events lost).
- Runtime module list is polluted by OptiScaler itself (it loads d3d11/vulkan); proxy_loaded check wrong because system dxgi.dll has the same name — fix: keep all paths per module name, record API before install or from the log.
- LogLevel 2 logs XeFG warnings every frame (~200 KB/min) — use LogLevel 3 after verification.
- nightly (v10) channel not tested; Watcher not wired into the agent; Steam shortcuts.vdf not scanned.
