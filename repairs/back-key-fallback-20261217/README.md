# Back keys keep their firmware function outside the game that binds them (2026-12-17)

Hot-patched into the installed backend 0.17.58.6 (backup in
`%LOCALAPPDATA%\ClawToolbox\repair-backups\before-back-key-fallback-20261217-222939`).

Before: as soon as any game profile bound M1 (OptiScaler's Insert key for AI LIMIT), the input layer set
M1 to F22 in the firmware for everything, so in other games, on the desktop and in the library M1 did
nothing instead of the firmware's LAlt+F12.

- `claw_input_layer.py` (`claw_input_layer.py.patch`, against the installed hot-patched file, which differs
  from `plugin/`): `_configure_args` sends `backFallback` = the firmware codes the layer took from M1 / M2
  (firmware.json) as keyboard / pad commands (`desktop_commands`); `_take_firmware` re-sends the
  configuration after it takes a back key.
- Engine (`../perf-20261114/InputLayer/Program.cs`, deployed as `ClawInput-0.17.58-linger.exe`; same change
  in `native/InputLayer/Program.cs`): every layout that leaves M1 / M2 unbound, and the no-layout case
  (library, desktop, `claw*`, not-games), gets the fallback; outside games the virtual pad still rests and
  only the back key's keys are sent (`BackOnly`).

Checked with `test_input_layer` and a key-catching window: M1 → LAlt+F12 for another game and for the
library (passthrough); M1 → Insert for AI-LIMIT.exe. (A scripted test's first ~100 ms still runs under the
previous layout, so its timeline shows one extra LAlt+F12 before the switch; real presses don't.)
