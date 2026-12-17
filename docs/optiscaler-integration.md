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

## Round 5 (2026-12-17) — shipped into Playrail

### What is installed
- **Backend** (installed agent 0.17.58.6, hand-deployed, additive): `app\claw_upscale\` +
  6 lines in `claw_agent.py` (puts the app folder on `sys.path` — the embedded runtime's
  `._pth` leaves it off — then `claw_upscale.agent.hook(...)`). Backup and one-click restore:
  `%LOCALAPPDATA%\ClawToolbox\repair-backups\*before-upscale-20261217-015032*`.
  New agent methods: `upscale_state(game)`, `upscale_set(game, changes)`, `upscale_tags()`;
  `note_game_launch` wrapped to run the pre-launch check; the process watcher starts with
  the agent. The library's bundled agent (Payload) was rebuilt from this install for the
  0.1.419 package, so a fresh backend install carries it too.
- **Library 0.1.419.1** (branch `claude/optiscaler-backend`, based on the 0.1.418.6 download
  page branch): 游戏配置 › 超分与补帧 (`Stage/WallStage.Upscale.cs`). Rows: OptiScaler
  switch (applies at once, toast; anti-cheat / online games need a second press within 3 s),
  游戏的超分 (what the game itself ships), 超分 (XeSS / FSR4), 渲染分辨率 (游戏决定 /
  1280×800 / 1129×706 / 960×600 / 1920×1200 — 16:10 panel), 补帧 (only when XeFG is
  possible), 上次运行 (生效 · XESS / 游戏没调用超分 / 没生效 / 还没运行). Games that
  can't use it show one line: 需要 mod / 32 位… / 没有 DLSS 2+… Game menu (Y on a card) shows the game's own tech as small flat tags (unified small corner r=8, no capsules) under the title, below the cover (0.1.419.3), from `upscale_tags`.

### End-to-end on the device (AI Limit, launched from the library each time)
1. 超分与补帧 › OptiScaler on → files in place, `claw-optiscaler.json` manifest.
2. Library launch → agent log `upscale: launch {... ok: True}`, watcher `start ... pid`.
3. Game's 抗锯齿 = DLAA → OptiScaler.log `NVSDK_NGX_D3D11_CreateFeature Creating new xess
   feature`; same spot (tunnel start), 30 s, Desktop Duplication, OSD off:
   game AA without upscaler 49.5 fps → XeSS 62.6 fps (+26 %, matches round 4).
4. Exit → verdict `verified`, `upscalerActive: ["xess"]`, log level dropped to errors only.
5. In-game AA back to TAA; OptiScaler off in the UI → 3051 files byte-identical.

Fixed on the way: log pattern missed `Creating new xess feature` (0.9.5 wording) so every run
was judged "loaded_no_upscaler"; a verified game (errors-only log) no longer degrades to
"applied" after a clean session.

### Decision logic (as implemented)
Scan (cached, refreshed when exe / Player.log change) → per game:
1. **blocked**: 32-bit exe; no exe found; a foreign OptiScaler / other proxy dll already in the
   folder; the community compat list says not working; our own verdict `incompatible`
   (crashed with OptiScaler before).
2. **unsupported**: no DLSS 2+ / FSR 2+ / XeSS input (DLSS 1 doesn't count).
3. **needs_mod**: compat list says the game needs a community mod first (Elden Ring, P3R).
4. **native**: game already ships XeSS (+XeFG): default is the game's own; OptiScaler can
   still be forced (XeSS / FSR4).
5. **ready**: DLSS / FSR2+ input, 64-bit, DX11/DX12/Vulkan → OptiScaler with
   - DLSS input: spoof (dxgi + fakenvapi) → XeSS (default) or FSR4 Lite (INT8);
   - FSR input: FSR → XeSS or FSR4 upgrade;
   - FG: DLSSG / FSRFG input on DX12 → XeFG; no FG input → OptiFG→XeFG only when it isn't
     experimental (Unity forced to DX12 is experimental, hidden in the UI);
   - render ratio override optional.
6. **risk**: anti-cheat (EAC / BattlEye / …) or online game → shown, needs a second press;
   EAC games get an offline launch note. Never bypassed.
Launch: library launch → pre-launch check (re-apply missing files, repair after a game
update, skip if incompatible). Exit: crash in the Windows log → roll back + `incompatible`;
log shows an upscaler → `verified`; otherwise `applied` + "游戏没调用超分".
Off: roll back from the manifest (waits for the game to release dlls), byte-identical.

### Library scope today (71 games scanned)
- ready 1: AI Limit (DLSS, DX11; XeSS / FSR4, no FG — no DX12 HDRP shaders).
- native 1: Cyberpunk 2077 (XeSS 2 + XeFG in game).
- needs_mod 2: Elden Ring (ERSS-FG mod, EAC → offline), Persona 3 Reload (P3R Enhanced).
- unsupported 16: no modern upscaler (most VNs, Monster Hunter: World = DLSS 1,
  Arknights Endfield launcher only).
- blocked 51: 32-bit (visual novels).

## Round 6 (2026-12-17) — OptiScaler panel (library 0.1.421.1, branch `claude/optiscaler-panel`)

- 游戏配置 row 超分与补帧 → **OptiScaler** with grey state by ▸ (可注入 / 已注入 / 生效 / 未生效 / 不可注入).
  Sub-page (`Stage/WallStage.Upscale.cs`, same RowSheet rows, focus frame and 是/否 dialog as the rest):
  info card (能否注入 + 原因, or 注入 = 已注入 and after a real run 生效 + 原因), Insert 键 pill (A records,
  B cancels), 一键注入 / 一键移除 with spinner and toast. Anti-cheat and key conflicts ask 是/否.
  Old upscaler / render-res / FG pickers removed.
- Backend (hot-patched into installed agent 0.17.58.6; backup `repair-backups\before-optiscaler-panel-20261217-205448`):
  `upscale_state` adds injectable / reason / injected / run / insert; new `upscale_insert(game, binding, force)`,
  `upscale_record(on)` (M1/M2 → F22/F23 in firmware while recording, auto-restore after 30 s);
  `insert.py` writes Insert into the game's input-layer layout (creates it from 全局 if needed, chord for combos)
  and removal strips it and reverts to 全局 if the profile was created by injection. `apply()` writes a fresh verdict.
- Verified on device: 9-nine 32-bit → 不可注入 / 32 位程序; AI Limit inject → 已注入; M1 recorded (firmware restored
  after); 手柄档位 shows 游戏配置档 + M1 → Insert; M2 → 是否改成 Insert？ / M2 已是截图; library launch → Insert
  (sent from an elevated helper) opens the OptiScaler 0.9.5 menu in game; exit at main menu → 未生效 · 游戏内没开 DLSS;
  一键移除 → 3051 files same size/mtime, top-level SHA-256 identical, game layout file gone, 手柄档位 back to 全局.
- Not verified: the physical M1 → Insert path in game. The input layer is not running on the device: pad is in MSI
  firmware mode (layer only runs in XInput mode) and every layer start since ~12-08 fails with 参数错误 because
  HidHide's whitelist read returns 0x57. The bundled Payload agent.zip does not carry the new claw_upscale yet.

### Input layer fix (2026-12-17, library 0.1.423.0)
- Root cause of 参数错误: HidHide's whitelist had grown to 65920 bytes; the driver reports the size but refuses
  to return a list over 64 KB (ERROR_INVALID_PARAMETER), so HidHideCLI and every input-layer start failed since
  ~12-08. The engine's `Hiding.Ensure` added each new game-library MSIX path while running and never removed
  the old one (journal: 136 ClawLibrary versions).
- Fix: `Hiding.Ensure` (native/InputLayer and repairs/perf-20261114/InputLayer, the deployed linger build) now
  removes entries it added that are no longer wanted. Deployed over the installed `ClawInput-0.17.58-linger.exe`
  (backup + journal + state in `repair-backups\before-hidhide-whitelist-20261217-221229`). The over-limit list
  was cleared with SetWhitelist; it could not be read for a backup (driver refuses, registry key SYSTEM-only).
  Checked: library upgrade 0.1.422.0 → 0.1.423.0 replaced the entry, whitelist stays at 8 entries.
- Pad switched from MSI firmware mode to XInput so the layer runs; with AI Limit's profile binding M1 the layer
  maps M1 to F22 in firmware (original LAlt+F12 kept in firmware.json for release).
- `test_input_layer` M1 with layout AI-LIMIT.exe → engine SendInput Insert down/up, received by a test window.
  Physical M1 in the running game not tested: Steam refused the launch (account in use on another PC).

## 跟随官方正式版自动更新（2026-12-18）

- 来源不变：只从 GitHub 官方 release 下载（走系统代理），sha256 对照 GitHub 公布的 digest。
- 后台启动、每次启动游戏时（后台线程，不拖慢启动）查一次最新正式版（6 小时缓存），有新版就下载校验。
- 换版本只在游戏没在运行时做：后台启动时、游戏退出后。先整套还原游戏原文件（逐个校验备份 sha256），再用同样的设置注入新版本，校验放下的文件；任何一步出错就退回上一版。nightly 通道不自动换。
- 玩家在 OptiScaler 菜单里保存过的 ini 改动（和我们写的不同的键）带到新版本，新版本没有的键丢掉。手柄档位里的 Insert 绑定不动。
- 换完后第一次在游戏库里启动这款游戏时弹一次「OptiScaler 已更新到 x.y.z」（agent 方法 `upscale_notice`）。
- 新版本上第一次运行就崩溃：退回上一版，并把这个版本记进这款游戏的 `skipTags`，之后不再自动换到它；正常跑完一次后不再保留退路。
- manifest 新增 `components`（注入用的各组件版本）和 `previous`（可退回的上一版）。12-17 之前的 manifest 只有 OptiScaler 版本号，从缓存目录补齐。
- 测试：在 AI LIMIT 上把缓存里的 nightly 包标成 v0.9.4-sim 当旧版本注入，走完失败退回、成功换新、崩溃退回三条路径，最后还原到测试前（游戏目录除了带时间戳的 claw-optiscaler.json 逐字节一致，settings.json / state.json 原样放回）。
- 已装后台热补：claw_upscale/agent.py、core.py、runtime.py，备份在 repair-backups\before-upscale-autoupdate-20261218-011849。游戏库 0.1.425.0。
