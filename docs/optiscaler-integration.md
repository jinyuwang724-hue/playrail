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

## Round 2 (2026-12-16)

### Anti-cheat / online policy (owner's call: never skip)
- Anti-cheat and "online game" no longer block. The plan carries `risk` entries
  (`anti_cheat` with mode offline/online, `online`); the frontend will ask once.
- Games whose AC is only needed online get an offline launch path (`OFFLINE_LAUNCH`
  in plan.py: Elden Ring, Armored Core VI): apply also places `steam_appid.txt`
  and the plan has `launch.exe` = the game exe, launched directly. Online play is
  unavailable while patched. No anti-cheat evasion is attempted for online games.
- Verified on Elden Ring: direct launch without steam_appid.txt -> Steam relaunch,
  EasyAntiCheat_EOS service starts; with steam_appid.txt -> no EAC process at all.
  With OptiScaler (forced, the game has no upscaler inputs) it loads as dxgi.dll
  offline; rollback byte-identical. Elden Ring stays `needs_mod` (ERSS-FG).
- Still blocked for technical reasons only: 32-bit exe, someone else's OptiScaler
  already in the folder, no exe found. Arknights Endfield / Wuthering Waves: only
  their launchers are installed, no game files to scan yet.

### Measuring without screen control
`Cyberpunk2077.exe --launcher-skip -skipStartScreen -benchmark` runs the built-in
benchmark and writes `Documents\CD Projekt Red\Cyberpunk 2077\benchmarkResults\*\
summary.json` + `frames.csv` (frames.csv has one row per *rendered* frame, so
rendered fps = rows / time; averageFps counts generated frames when the game knows
about its FG). PresentMon 2.5.1 records nothing unelevated (ETW events lost).

### Cyberpunk 2077 results (B390, battery 31%->22%, 25 W DC, 1920x1200, same settings)
| run | upscaler path | FG | output fps | rendered fps |
|---|---|---|---|---|
| native (1st) | game XeSS 2.0.1 | game XeFG | 60.8 | 30.4 |
| 0.9.5, game set to XeSS | spoofed -> DLSS input -> XeSS | DLSSG off -> none | 29.0 | 29.0 |
| 0.9.5, game set to DLSS+DLSS FG | DLSS -> XeSS 2.0.2 | DLSSG -> XeFG | 53.3 | 26.7 |
| 0.9.5 fsr4 profile | DLSS -> FSR 4.1.2 (INT8 Lite forced) | DLSSG -> XeFG | 47.9 | 24.0 |
| v10 nightly 20261215 | DLSS -> XeSS | DLSSG -> XeFG | 46.7 | 23.4 |
| native (last, drift check) | game XeSS | game XeFG | 55.5 | 27.8 |

Conclusions for the B390:
- A game with native XeSS 2 (+XeFG) is fastest as is -> plan status `native`, not
  installed by default (still installable with profile fsr4 or --force).
- Spoofing makes the game take the DLSS path, so the game's own XeFG option goes
  away; FG then only works if the game's DLSS FG is switched on (DLSSG -> XeFG).
  Frontend must set/ask the in-game upscaler to DLSS + DLSS FG after install.
- XeSS beats FSR4 Lite by ~10 % here; FSR4 Lite is the image-quality option.
  FSR4 model in use is not in the log at LogLevel 2 (watermark is on; needs eyes).
- 0.9.5 stable stays the default; v10 pre1 was slower and changed log strings
  (`TryCreateOptiFeature Creating XeSS upscaler feature`, both are matched).

### Other fixes
- runtime: modules per name keep all paths (proxy vs system dxgi.dll); API is not
  recorded while OptiScaler is loaded (it loads d3d11/vulkan itself), stored as
  `api_with_optiscaler` instead.
- verify: real log strings; verdict `upscaler_active` + upscaler names + XeFG flag;
  after a verified run the ini goes to LogLevel 4 (XeFG writes a warning per frame).
- Watcher repairs files after a game update when the game exits.
- Agent hook: `claw_upscale.runtime.start_in_agent()` from claw_agent.run() (repo).
  The live agent runs from `C:\Program Files\ClawToolbox\Agent\releases\0.17.58.6-...`
  (admin-only), so it only goes live with the next elevated backend deploy; a
  patch to %LOCALAPPDATA%\ClawToolbox\app was made and reverted (not the live copy).

## Not done yet / known issues
- Watcher goes live only with the next elevated backend deploy.
- FSR4 Lite vs FSR3 fallback confirmed only by the on-screen watermark.
- Only one DLSS game on the device (Cyberpunk, which is better native); no DLSS-only game to prove the main use case yet.
- Steam shortcuts.vdf not scanned.

## Round 3 (2026-12-16) — why the owner uses OptiScaler (test goals, not planner rules)
A. Games WITHOUT XeSS but with DLSS/FSR: does OptiScaler bring XeSS (+XeFG) to them,
   and is it better on the B390 than the game's own FSR / no upscaler? (fps + log)
B. Games with only FSR2/FSR3 (no FSR4): does OptiScaler upgrade them to FSR4 INT8
   Lite correctly (watermark/log), and what does it cost vs native FSR2/3?
Games with native XeSS stay native (Cyberpunk result above agrees).

Owned-but-not-installed candidates (Steam appinfo.vdf + librarycache vs compat list):
AI Limit 23.9 GB (DLSS), Monster Hunter Rise 36.9 GB (DLSS), Palworld 42.3 GB (DLSS);
no confirmed FSR2/3-only game in the library. None has a scripted benchmark; fps can
be read from the agent (`get_osd_state` etc. over the agent.json port/token) while
someone plays.

## Round 4 (2026-12-17) — AI Limit (test A: game without XeSS)
Game: Unity 2022.3 HDRP, DX11, ships `nvngx_dlss.dll` 3.1.11 (no FSR/XeSS dlls).
In-game 抗锯齿: TAA / SMAA / FSR3 (native-res AA) / DLAA (only listed when DLSS is
available, i.e. with OptiScaler spoofing) / 关闭. The "DLAA" entry actually asks NGX for
Quality mode: render 1282x722 -> 1920x1080.

Method (owner away, no OSD — it caused image retention): game launched directly from a
non-elevated shell with a temporary `steam_appid.txt` (a Steam-launched game runs elevated
because Steam is, so injected keys are blocked by UIPI); scripted keys pass the title, load
the save and stand still; frames counted with DXGI Desktop Duplication (frames reaching the
screen, no overlay, no admin); screenshots the same way. Battery, 15 W limit, 1920x1080,
v-sync on, same spot, 30 s each.

| Config | fps |
|---|---|
| Native TAA | 41.2 / 41.9 (rerun) |
| Native FSR3 (native-res AA) | 35.8 |
| OptiScaler DLSS->XeSS, render 1282x722 (game's "DLAA") | 51.9 (+26 % vs TAA) |
| OptiScaler XeSS at ratio 1.0 (XeSS as AA) | 39.0 |
| OptiScaler DX12 + OptiFG->XeFG (-force-d3d12) | black screen: build has no DX12 HDRP kernels (`Kernel 'KDepthDownsample8DualUav' not found`) |

Image: XeSS upscaled is as sharp as native TAA at this spot (crops in the session scratchpad).
Rollback: 3051 files byte-identical; in-game AA set back to TAA.
Code: Unity API from Player.log; `--fg xefg` (OptiFG->XeFG, Unity adds -force-d3d12, marked
experimental); `--ratio`; rollback waits for DLLs to unlock.
