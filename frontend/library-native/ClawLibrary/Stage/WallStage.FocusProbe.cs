// 焦点移动自测（--state=recfocus，只读）：开搜索页（自绘页），塞一组结果，↓ 走两步，录下焦点框弹过去的过程。不启动、不改任何东西。
using ClawLibrary.Data;
using ClawLibrary.Engine;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    internal async Task RecFocusAsync()
    {
        await Task.Delay(2500);
        string dir = Path.Combine(App.CacheDir, "rec");
        async Task Clip(string name, Action act, int ms)
        {
            var r = new FrameRecorder { Full = true };
            if (!r.Start(HostWindow)) return;
            await Task.Delay(80);
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            act();
            await Task.Delay(ms);
            Log.Info($"recfocus {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "focus-" + name), t0)} frames");
        }
        try
        {
            if (_cs?.Page is not { } p) throw new InvalidOperationException("no page");
            // 首页卡片排 → 游戏菜单 → 右侧栏，各录一次换焦点
            if (p.Style == HomeStyle.Row && p.Tab == 0)
            {
                // 不录帧先量一遍（录帧本身吃 GPU）：每一步 Move 在 UI 线程上花多久、之后 600 ms 里合成帧率和掉帧数
                foreach (var (tag, d) in new[] { ("u1", Direction.Up), ("u2", Direction.Up), ("u3", Direction.Up), ("d1", Direction.Down), ("d2", Direction.Down),
                    ("d3", Direction.Down), ("back", Direction.Up), ("r", Direction.Right), ("l", Direction.Left), ("r2", Direction.Right), ("l2", Direction.Left) })
                {
                    var a = Dwm.Read();
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    Move(d);
                    double ui = sw.Elapsed.TotalMilliseconds;
                    await Task.Delay(1);
                    double ui2 = sw.Elapsed.TotalMilliseconds;
                    await Task.Delay(600);
                    var b = Dwm.Read();
                    var (fps, miss) = Dwm.Rate(a, b);
                    Log.Info($"recfocus perf {tag}: move {ui:0.0} ms (+next {ui2:0.0}), missed {miss} @ {b.RefreshHz:0} Hz");
                    await Task.Delay(300);
                }
                await Clip("home-right", () => Move(Direction.Right), 600);
                await Task.Delay(500);
                // 卡片 ↑ 到成就 / 顶栏 / 页签，再 ↓ 回来：各套焦点框之间的交接
                for (int i = 1; i <= 3; i++)
                {
                    await Clip("h-u" + i, () => Move(Direction.Up), 600); await Task.Delay(300);
                    // 顶栏图标 ↓ 成就（小圆 → 大框换形），再 ↑ 回图标
                    if (i == 2) { await Clip("cg-ach", () => Move(Direction.Down), 600); await Task.Delay(300); Move(Direction.Up); await Task.Delay(700); }
                }
                for (int i = 1; i <= 3; i++) { await Clip("h-d" + i, () => Move(Direction.Down), 600); await Task.Delay(300); }
                // h-d3 是卡片 ↓ 到下面那部分；再 ↑ 回卡片
                await Task.Delay(600);
                await Clip("h-back", () => Move(Direction.Up), 700);
                await Task.Delay(600);
                // 每张卡 ↑ 去哪（日志 cards up），再 ↓ 回来、→ 下一张
                for (int k = 0; k < 9; k++) { Move(Direction.Up); await Task.Delay(450); Move(Direction.Down); await Task.Delay(450); Move(Direction.Right); await Task.Delay(450); }
                // 卡片排滚动：→ 走 8 下、← 走 8 下，记选中第几张、排滚到哪、焦点卡在屏幕上的格
                if (p.Rw is { } rwp) { for (int t = 0; t < 5 && (rwp.PanelFocus >= 0 || rwp.XFocus); t++) { Back(); await Task.Delay(400); if (_rm != null || _rs != null) break; } }
                foreach (var d in new[] { Direction.Right, Direction.Right, Direction.Right, Direction.Right, Direction.Right, Direction.Right, Direction.Right, Direction.Right,
                    Direction.Left, Direction.Left, Direction.Left, Direction.Left, Direction.Left, Direction.Left, Direction.Left, Direction.Left })
                {
                    Move(d); await Task.Delay(350);
                    Log.Info($"recfocus row {d}: sel {p.Sel} scroll {RwScrollOf(p)} slot {p.Sel - RwScrollOf(p)}");
                }
                RmShow(p); await Task.Delay(1000);
                await Clip("menu-down", () => Move(Direction.Down), 600);
                Back(); await Task.Delay(900);
                SpOpen(p); await Task.Delay(1500);
                await Clip("side-down", () => Move(Direction.Down), 600);
                Back(); await Task.Delay(1000);
            }
            var s = new SrState { Query = "a", Searched = true };
            s.Results = SearchItems("a").Where(g => g.Kind == ItemKind.Game).Take(60).ToList();
            s.Sel = s.Results.Count > 0 ? 0 : -1;
            RsOpen(new LibraryItem { Id = "__search", Title = "搜索", Kind = ItemKind.Game }, p, SrPage(s));
            await Task.Delay(1500);
            await Clip("down1", () => Move(Direction.Down), 450);
            await Task.Delay(400);
            await Clip("up-field", () => { Move(Direction.Up); Move(Direction.Up); }, 450);
            await Task.Delay(400);
            Back(); await Task.Delay(700);
        }
        catch (Exception ex) { Log.Error("recfocus", ex); }
        Log.Info("recfocus done");
    }
}
