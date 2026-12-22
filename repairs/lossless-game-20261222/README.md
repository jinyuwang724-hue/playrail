# 小黄鸭每款游戏的开关按键（2026-12-22）

- 新文件 claw_lossless_game.py（源码在 plugin/），claw_agent.py 在 claw_upscale 之后挂上它：`lossless_pad`、`lossless_hotkey`，`game_settings_get` 的 lossless 多出 hotkey / padKey / padBinding。
- 按键存进这款游戏的手柄游戏配置档，发的是小黄鸭自己的热键；记录在 data\lossless-pad.json。热键在哪里改（这里、设置 › 小黄鸭、小黄鸭软件）都会同步进各游戏的配置档。
- 小黄鸭的热键全软件只有一个，所以各游戏共用。
- 启动开了自动打开或录了开关按键的游戏时，小黄鸭没开就先开（以前只有开了帧生成才会开）。
- 装：`python apply.py "<release>\app"`，再结束并运行计划任务 \ClawToolbox\Agent。测试：`python tests/lossless_game_test.py "<release>\app"`。
- 原文件备份：%LOCALAPPDATA%\ClawToolbox\repair-backups\lossless-game-20261222。
