# OSD 帧数：各档都显示游戏自己的帧（2026-12-22）

现象：怪猎世界 + 小黄鸭补帧，OSD 1 档帧数有波动，2–4 档固定在屏幕刷新率（120）。

原因：
- 小黄鸭在跑时，OSD 跟踪的是小黄鸭输出窗口的呈现数。小黄鸭用 DXGI 抓屏，2–4 档的整条 OSD 一直在重绘，抓屏每个刷新都有"新画面"，输出就钉死在 120，和游戏本身多流畅无关（1 档窗口小，不明显）。
- PresentMon 服务 / ETW 的"显示帧"在这台机器上会按刷新率计数（游戏 55 帧时读到 120）。

修改（热补丁到 Program Files\ClawToolbox\Agent\releases\0.17.58.6-741A4BA8…\app）：
- `claw_power._osd_trace_target` 直接返回游戏本身，不再改去跟踪小黄鸭输出。
- `claw_power._set_frame_sample`：显示帧 > 呈现帧 ×1.1 时丢弃显示帧，用呈现帧。
- `claw_presentmon.PresentSamples.poll`：同样的判断，曲线也改用呈现帧。

实测：补丁后 1 / 2 / 4 档都读游戏进程，呈现帧 35–57 波动，各档一致。
原文件备份：%LOCALAPPDATA%\ClawToolbox\repair-backups\osd-game-fps-20261222\release-0.17.58.6。
重装 apply.py：复制发行版 app 两个文件到临时目录，`python apply.py <目录>`，再用管理员权限拷回并重启 \ClawToolbox\Agent。
