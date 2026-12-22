// 单行首页的录屏自测（--state=recrow）：静帧 + 左右翻几张的录屏（看弹簧、放大和焦点框流光）。
// 每段用 FrameRecorder 录本窗口合成出来的每一帧，存到 rec\row-*。
using ClawLibrary.Data;
using ClawLibrary.Engine;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    /// <summary>--state=recrow：「单行」首页静帧（原分辨率 png）+ 左右翻几张的录屏（看弹簧、放大和焦点框流光）。</summary>
    internal async Task RecRowAsync()
    {
        await Task.Delay(2500);
        string dir = Path.Combine(App.CacheDir, "rec");
        async Task Still(string name)
        {
            await Task.Delay(1500);
            var r = new FrameRecorder { Full = true };
            if (!r.Start(HostWindow)) return;
            await Task.Delay(300);
            int n = await r.StopAndSaveAsync(Path.Combine(dir, "row-" + name), System.Diagnostics.Stopwatch.GetTimestamp());
            Log.Info($"recrow {name}: {n} frames");
        }
        async Task Rec(string name, Action act, int ms)
        {
            var r = new FrameRecorder();
            if (!r.Start(HostWindow)) { act(); await Task.Delay(ms); return; }
            long m = System.Diagnostics.Stopwatch.GetTimestamp();
            await Task.Delay(120);
            act();
            await Task.Delay(ms);
            Log.Info($"recrow {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "row-" + name), m)} frames");
        }
        try
        {
            await Still("home");
            var rec = new FrameRecorder();
            if (rec.Start(HostWindow))
            {
                long mark = System.Diagnostics.Stopwatch.GetTimestamp();
                await Task.Delay(400);
                foreach (var d in new[] { Direction.Right, Direction.Right, Direction.Right, Direction.Right, Direction.Left, Direction.Left })
                { Move(d); await Task.Delay(650); }
                Move(Direction.Right); await Task.Delay(120); Move(Direction.Right); await Task.Delay(1200);   // 连按打断
                int n = await rec.StopAndSaveAsync(Path.Combine(dir, "row-move"), mark);
                Log.Info($"recrow move: {n} frames");
            }
            await Still("after");
            // 左上面板：↑ 进面板，→ 到 Steam，A 切过去；网格里走几步；B 回首页
            Move(Direction.Up); await Still("panel");
            Move(Direction.Right); await Task.Delay(300);
            var sw = new FrameRecorder();
            if (sw.Start(HostWindow))
            {
                long m2 = System.Diagnostics.Stopwatch.GetTimestamp();
                Activate(); await Task.Delay(900);
                Log.Info($"recrow switch: {await sw.StopAndSaveAsync(Path.Combine(dir, "row-switch"), m2)} frames");
            }
            else { Activate(); await Task.Delay(1200); }
            await Still("steam");
            Move(Direction.Down); await Task.Delay(400); Move(Direction.Down); await Task.Delay(400);
            Move(Direction.Right); await Task.Delay(400); Move(Direction.Right); await Still("steam-grid");
            Back(); await Task.Delay(1200); await Still("back-home");
            // 游戏菜单：Y 打开，往下两行，B 关
            // 开菜单的动画逐帧录下来（和 Cocoon 视频对照）；先往右挪两张，起点在目标右边
            Move(Direction.Right); await Task.Delay(500); Move(Direction.Right); await Task.Delay(800);
            var mo = new FrameRecorder();
            if (mo.Start(HostWindow))
            {
                long m3 = System.Diagnostics.Stopwatch.GetTimestamp();
                await Task.Delay(150);
                CsGameSettings(); await Task.Delay(700);
                Log.Info($"recrow menuopen: {await mo.StopAndSaveAsync(Path.Combine(dir, "row-menuopen"), m3)} frames");
                var mc = new FrameRecorder();
                if (mc.Start(HostWindow))
                {
                    long m4 = System.Diagnostics.Stopwatch.GetTimestamp();
                    await Task.Delay(100);
                    Back(); await Task.Delay(500);
                    Log.Info($"recrow menuclose: {await mc.StopAndSaveAsync(Path.Combine(dir, "row-menuclose"), m4)} frames");
                }
                CsGameSettings(); await Task.Delay(800);
            }
            else CsGameSettings();
            await Still("menu");
            await Rec("menumove", () => Move(Direction.Down), 400); Move(Direction.Down); await Still("menu2");
            // 菜单里再按 Y 进编辑；A 进编辑元数据，往下走几行；B 一路退回
            await Rec("editopen", CsGameSettings, 1300); await Still("edit");
            await Rec("metapush", Activate, 900); await Still("meta");
            // 文字输入：标题这一行按 A，录输入卡出现，B 取消（不改资料）
            await Rec("editfield", Activate, 700); await Still("field");
            Back(); await Task.Delay(500);
            await Rec("sheetmove", () => Move(Direction.Down), 400);
            for (int i = 0; i < 5; i++) { Move(Direction.Down); await Task.Delay(220); }
            await Still("meta2");
            // 退回编辑 → 封面管理：A 到 SteamGridDB 取图，切到背景页签
            await Rec("pop", () => Back(), 800);
            Move(Direction.Down); await Task.Delay(300); Activate(); await Still("art");
            Activate(); await Task.Delay(7000); await Still("art2");
            CsSwitchTab(1); await Still("art3");
            await Rec("artpop", () => Back(), 800);
            // 刮削游戏：只看页面和匹配（不按开始，免得改了用户的资料）
            Move(Direction.Down); await Task.Delay(300); Activate(); await Task.Delay(5000); await Still("scrape");
            if (_rs is { } prs)
            {
                // 刮削进度页：只用 LaunchBox 的资料假装刮到（只读，不写游戏库），看两种状态
                var fake = new ScState { Busy = true, Step = 4, Status = "正在取 SteamGridDB 的图" };
                await LaunchBoxDb.EnsureAsync(_ => { });
                if (LaunchBoxDb.Find(new[] { prs.Item.Title, "Wuthering Waves" }, null) is { } lbg)
                {
                    fake.Got = new() { ["title"] = lbg.Name, ["developer"] = lbg.Developer ?? "", ["publisher"] = lbg.Publisher ?? "", ["released"] = lbg.Date ?? "", ["genre"] = lbg.Genres ?? "", ["description"] = lbg.Overview ?? "" };
                    foreach (var (k, v) in lbg.Images) fake.ArtUrl[k] = v;
                }
                await Rec("progress", () => RsPush(ScProgressPage(fake, prs.Item)), 900);
                await Task.Delay(3000); await Still("progress2");
                fake.Busy = false; fake.Done = true; fake.Step = ScSteps; fake.Status = "完成 · 资料 5 项 · 图片 3 张"; fake.Wrote = new() { "p", "logo" };
                RsPaintSoon(); await Still("progress3");
                RsPop(); await Task.Delay(500);
            }
            // 下拉框：刮削方式展开（录下展开和焦点框收到选项），看一眼，B 收起
            Move(Direction.Down); await Task.Delay(300);
            await Rec("dropopen", Activate, 700); await Still("drop");
            Back(); await Task.Delay(400);
            // 多选下拉：资料类型（勾掉第一项看一眼再勾回来，不改设置）
            for (int i = 0; i < 4; i++) { Move(Direction.Down); await Task.Delay(220); }
            await Rec("multiopen", Activate, 600);
            Activate(); await Task.Delay(300); await Still("multi");
            Activate(); await Task.Delay(300); Back(); await Task.Delay(400);
            // 开关：刮削资料关掉再打开（录子项收起 / 展开、圆钮滑动），设置还原
            Move(Direction.Up); await Task.Delay(300);
            await Rec("toggleoff", Activate, 700);
            await Rec("toggleon", Activate, 800);
            // 来源排序：焦点落到 LaunchBox（↓↑ 展开成十字键按钮），→ 挪到第一，← 挪回去
            Move(Direction.Down); await Task.Delay(250); Move(Direction.Down); await Task.Delay(400);
            await Rec("orderfocus", () => Move(Direction.Down), 500);
            await Rec("ordermove", () => Move(Direction.Right), 700);
            Move(Direction.Left); await Task.Delay(400);
            for (int i = 0; i < 9; i++) { Move(Direction.Down); await Task.Delay(200); }
            await Still("scrape2");
            {
                // LaunchBox 索引：下载 + 建索引 + 查两款（只读，不写用户资料）
                var sw2 = System.Diagnostics.Stopwatch.StartNew();
                bool ok = await LaunchBoxDb.EnsureAsync(m => Log.Info($"recrow lb: {m}"));
                var w = LaunchBoxDb.Find(new[] { "鸣潮", "Wuthering Waves" }, null);
                var h = LaunchBoxDb.Find(new[] { "Hollow Knight" }, "367520");
                Log.Info($"recrow lb ready={ok} {sw2.ElapsedMilliseconds} ms; ww={w?.Name}/{w?.Developer}/{w?.Date}/{string.Join(",", w?.Images.Keys ?? Enumerable.Empty<string>())}; hk={h?.Name}/{h?.Publisher}/{string.Join(",", h?.Images.Keys ?? Enumerable.Empty<string>())}");
            }
            Back(); await Task.Delay(500);
            await Rec("sheetclose", () => Back(), 600); Back(); await Task.Delay(500);
            // 游戏配置：小黄鸭、功耗档位
            if (_rm == null) { CsGameSettings(); await Task.Delay(600); }
            Move(Direction.Down); await Task.Delay(250); Move(Direction.Down); await Task.Delay(250); Activate(); await Task.Delay(2500); await Still("config");
            Activate(); await Still("config-duck");
            Back(); await Task.Delay(400);
            for (int i = 0; i < 3; i++) { Move(Direction.Down); await Task.Delay(250); }
            Activate(); await Still("config-power");
            Back(); await Task.Delay(400); Back(); await Task.Delay(400); Back(); await Task.Delay(600);
            // 正在玩（只录界面，不按强制退出）：拿焦点卡假装在跑（进程借资源管理器），X 退出小窗，B；→ 再 A 切换小窗，B；最后会话卡
            if (_cs?.Page is { Tab: 0 } rp && rp.Sel < rp.Items.Count && System.Diagnostics.Process.GetProcessesByName("explorer").FirstOrDefault() is { } shell)
            {
                var item = rp.Items[rp.Sel];
                _game = new GameSession { Item = item, Source = SessionSource.Window, Pending = false, Pid = shell.Id, ProcessStart = shell.StartTime, Started = DateTime.Now.AddMinutes(-39) };
                RwMarkRunning(rp);
                await Still("running");
                await Rec("quitopen", () => RwQuitFocused(), 600); await Still("quit");
                Back(); await Task.Delay(500);
                Move(Direction.Right); await Task.Delay(500);
                await Rec("switchopen", Activate, 600); await Still("switch");
                Back(); await Task.Delay(500);
                Move(Direction.Left); await Task.Delay(400);
                _game = null;
                RwMarkRunning(rp);
                await Rec("toast", () => RwSessionToast(item, TimeSpan.FromMinutes(39)), 900);
                await Task.Delay(4500);
            }
        }
        catch (Exception ex) { Log.Error("recrow", ex); }
        Log.Info("recrow done");
    }
}
