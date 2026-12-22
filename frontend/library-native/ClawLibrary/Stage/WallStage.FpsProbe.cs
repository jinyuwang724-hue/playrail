// 12-22 jinyu「120 Hz 的屏幕只有 60 帧的动画很卡」：把各处动画按真实速度走一遍，量每段动画真正出了多少帧（--state=fps）。
// 一次录像从头录到尾，按时间切段；每段只看有画面在动的那几截（隔 60 ms 以上没有新帧算停住，不计入帧率，但动画开头的停顿单独记）。
using System.Diagnostics;
using ClawLibrary.Engine;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Media;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    internal static bool FpsShort;
    internal Task FpsShortAsync() { FpsShort = true; return FpsAllAsync(); }
    internal async Task FpsAllAsync()
    {
        await Task.Delay(4000);
        var rec = new FrameRecorder { CountOnly = true };
        if (!rec.Start(HostWindow)) return;
        await Task.Delay(1500);

        async Task Seg(string name, Func<Task> act)
        {
            MarkInput();
            long t0 = Stopwatch.GetTimestamp();
            bool on = true; double ui = 0;
            async Task Beat() { long last = Stopwatch.GetTimestamp(); while (on) { await Task.Delay(4); long now = Stopwatch.GetTimestamp(); ui = Math.Max(ui, FrameRecorder.QpcMs(now - last)); last = now; } }
            var beat = Beat();
            await act();
            long t1 = Stopwatch.GetTimestamp();
            on = false; await beat;
            List<long> t; lock (rec.Times) t = rec.Times.Where(x => x >= t0 && x <= t1).ToList();
            var g = new List<double>();
            for (int i = 1; i < t.Count; i++) g.Add(FrameRecorder.QpcMs(t[i] - t[i - 1]));
            var move = g.Where(x => x < 60).OrderBy(x => x).ToList();
            if (move.Count < 3) { Log.Info($"fps {name}: no motion ({t.Count} frames)"); return; }
            double P(double q) => move[(int)Math.Min(move.Count - 1, move.Count * q)];
            Log.Info($"fps {name}: {move.Count * 1000 / move.Sum():0} fps | median {P(.5):0.0} p95 {P(.95):0.0} | >12.5ms {move.Count(x => x > 12.5) * 100 / move.Count}% >20ms {move.Count(x => x > 20)} >60ms [{string.Join(" ", g.Where(x => x >= 60).Select(x => x.ToString("0")))}] | first {FrameRecorder.QpcMs(t[0] - t0):0} ui {ui:0} | {t.Count} frames");
        }
        async Task Keys(Direction d, int n, int ms) { for (int i = 0; i < n; i++) { Move(d); await Task.Delay(ms); } }
        async Task Do(Action a, int ms) { a(); await Task.Delay(ms); }
        async Task Home() { for (int i = 0; i < 8 && (_ccOpen || _rs != null || _sp != null || _hd != null || LsAnyPageOpen); i++) { Back(); await Task.Delay(900); } }

        try
        {
            for (int k = 0; k < 4 && _cs?.Page is { Tab: not 0 }; k++) { CsSwitchTab(-1); await Task.Delay(1200); }
            if (_cs?.Page is not { Tab: 0 }) { Log.Info("fps: not home"); return; }
            var dwm = Dwm.Read();
            {
                int n = 0; void T(object? s, object e) => n++;
                CompositionTarget.Rendering += T; await Task.Delay(1500); CompositionTarget.Rendering -= T;
                var (rate, missed) = Dwm.Rate(dwm, Dwm.Read());
                Log.Info($"fps clock: xaml rendering {n / 1.5:0}/s, dwm {rate:0}/s missed {missed}, bg {_prefs.CocoonBg} video {_rwVideo != null} {_rwVideo?.Path} hero {_ah != null}");
            }
            await Seg("home-idle", () => Task.Delay(1500));
            await Seg("home-right-step", () => Keys(Direction.Right, 3, 600));
            await Seg("home-right-hold", () => Keys(Direction.Right, 6, 130));
            await Seg("home-left-hold", () => Keys(Direction.Left, 9, 130));
            await Task.Delay(500);
            for (int r = 0; r < (FpsShort ? 4 : 2); r++)
            {
                await Seg("down-open", () => Do(() => Move(Direction.Down), 800));
                await Seg("down-scroll", async () => { await Keys(Direction.Down, 3, 350); await Keys(Direction.Up, 3, 350); });
                await Seg("down-close", () => Do(() => Back(), 800));
                await Home(); await Task.Delay(400);
            }
            await Seg("tab-next", () => Do(() => CsSwitchTab(1), 900));
            await Seg("grid-move", async () => { await Keys(Direction.Right, 3, 200); await Keys(Direction.Down, 3, 350); await Keys(Direction.Up, 3, 350); });
            await Seg("tab-prev", () => Do(() => CsSwitchTab(-1), 900));
            for (int k = 0; k < 4 && _cs?.Page is { Tab: not 0 }; k++) { CsSwitchTab(-1); await Task.Delay(1200); }
            if (FpsShort) for (int r = 0; r < 2; r++)
            {
                await Seg("tab-next", () => Do(() => CsSwitchTab(1), 900)); await Task.Delay(1200);
                await Seg("tab-prev", () => Do(() => CsSwitchTab(-1), 900)); await Task.Delay(1200);
            }
            if (!FpsShort && _cs?.Page is { } p)
            {
                await Seg("menu-open", () => Do(() => RmShow(p), 800));
                await Seg("menu-move", async () => { await Keys(Direction.Down, 3, 200); await Keys(Direction.Up, 3, 200); });
                await Seg("menu-close", () => Do(() => Back(), 700));
                await Home();
                await Seg("side-open", () => Do(() => SpOpen(p), 800));
                await Seg("side-move", async () => { await Keys(Direction.Down, 5, 180); await Keys(Direction.Up, 5, 180); });
                await Seg("side-close", () => Do(() => Back(), 700));
                await Home();
                await Seg("left-open", () => Do(() => LsOpen(p, 0), 800));
                await Seg("left-move", async () => { await Keys(Direction.Down, 4, 180); await Keys(Direction.Up, 4, 180); });
                await Seg("left-close", () => Do(() => Back(), 700));
                await Home();
                await Seg("download-open", () => Do(() => DlOpen(p), 900));
                await Seg("download-close", () => Do(() => Back(), 800));
                await Home();
                foreach (var id in new[] { "perf", "pad", "disp", "sys", "set", "shot" })
                {
                    if (_cs?.Page is not { } q) break;
                    LsOpen(q, 0); await Task.Delay(700);
                    if (_ls is not { } ls) continue;
                    await Seg(id + "-open", () => Do(() => LsGo(ls, id), 1000));
                    await Task.Delay(700);
                    await Seg(id + "-cats", async () => { await Keys(Direction.Down, 2, 450); await Keys(Direction.Up, 2, 450); });
                    if (id != "shot") Activate(); else Move(Direction.Right);
                    await Task.Delay(400);
                    await Seg(id + "-rows", async () => { await Keys(Direction.Down, 6, 220); await Keys(Direction.Up, 6, 220); });
                    await Seg(id + "-back", () => Do(() => Back(), 800));
                    await Home();
                }
            }
            if (_cs?.Page is { } h && h.Items.Count > 0)
            {
                // 只看启动画面的动画，不真的启动
                await Seg("curtain-in", () => Do(() => ShowLaunchCurtain(h.Items[h.Sel]), 900));
                await Seg("curtain-spin", () => Task.Delay(1200));
                await Seg("curtain-out", () => Do(() => DropLaunchCurtain(animate: true), 800));
            }
        }
        catch (Exception ex) { Log.Error("fps", ex); }
        rec.StopCount();
        Log.Info("fps done");
    }

    /// <summary>首页停着（只有焦点框流光在转）和往下滑，逐样关掉，看是谁把帧率压到一半（--state=fpsab）。</summary>
    internal async Task FpsAbAsync()
    {
        await Task.Delay(4000);
        for (int k = 0; k < 4 && _cs?.Page is { Tab: not 0 }; k++) { CsSwitchTab(-1); await Task.Delay(1200); }
        if (_cs?.Page is not { Tab: 0, Rw: { } rw } p) { Log.Info("fpsab: not home"); return; }
        var rec = new FrameRecorder { CountOnly = true };
        if (!rec.Start(HostWindow)) return;
        await Task.Delay(1200);
        async Task<string> Q(Func<Task> act)
        {
            long t0 = Stopwatch.GetTimestamp(); await act(); long t1 = Stopwatch.GetTimestamp();
            List<double> g = new(); lock (rec.Times) { var t = rec.Times.Where(x => x >= t0 && x <= t1).ToList(); for (int i = 1; i < t.Count; i++) g.Add(FrameRecorder.QpcMs(t[i] - t[i - 1])); }
            var m = g.Where(x => x < 60).OrderBy(x => x).ToList();
            return m.Count < 3 ? "-" : $"{m.Count * 1000 / m.Sum():0} (med {m[m.Count / 2]:0.0}, >12.5 {m.Count(x => x > 12.5) * 100 / m.Count}%)";
        }
        Dictionary<int, double> Cpu() { var d = new Dictionary<int, double>(); foreach (ProcessThread t in Process.GetCurrentProcess().Threads) try { d[t.Id] = t.TotalProcessorTime.TotalMilliseconds; } catch { } return d; }
        async Task Phase(string name)
        {
            MarkInput();
            await Task.Delay(350);
            var c0 = Cpu(); long q0 = Stopwatch.GetTimestamp();
            string idle = await Q(() => Task.Delay(1000));
            var c1 = Cpu(); double ms = FrameRecorder.QpcMs(Stopwatch.GetTimestamp() - q0);
            double fr; lock (rec.Times) fr = rec.Times.Count(x => x >= q0 && FrameRecorder.QpcMs(x - q0) <= ms);
            var top = c1.Select(x => (x.Key, V: (x.Value - c0.GetValueOrDefault(x.Key)) / ms * 100)).OrderByDescending(x => x.V).Take(4);
            string move = "";
            Log.Info($"fps ab {name}: idle {idle} | move {move} | cpu {string.Join(" ", top.Select(x => $"{x.Key}:{x.V * ms / 100 / Math.Max(1, fr):0.0}ms/f"))}");
        }
        bool Vis(Visual v) { for (Visual? x = v; x != null; x = x.Parent) if (!x.IsVisible || x.Opacity == 0) return false; return true; }
        try
        {
            foreach (var (pn, g) in _glass) if (g.Live is { } lv) Log.Info($"fps glass {g.P.X:0},{g.P.Y:0} {g.P.W:0}x{g.P.H:0} r{g.P.R:0} sprites {lv.Layer.Children.Count} vis {Vis(lv.Root)} op {pn.Opacity:0.0} xb {g.ExtraBlur}");
            await Phase("new");
            var all = _glass.Where(g => g.Value.Live != null && Vis(g.Value.Live.Root)).ToList();
            void Resync() { foreach (var (pn, g) in all) if (pn.Parent is ContainerVisual host) LgSyncLive(g, pn, host, rw); }
            string dir = Path.Combine(App.CacheDir, "rec");
            async Task Still(string name) { var r = new FrameRecorder { Full = true, MaxFrames = 1 }; if (r.Start(HostWindow)) { await Task.Delay(250); await r.StopAndSaveAsync(Path.Combine(dir, "ab-" + name), Stopwatch.GetTimestamp()); } }
            void Set(bool small, bool pair, bool clip, bool center, bool strips = false) { LgSmallT2DOn = small; LgPairOn = pair; LgRectClipOn = clip; LgCenterPlainOn = center; LgRingStripsOn = strips; Resync(); }
            void Show(bool on) { foreach (var g in all) g.Value.Live!.Visible = on; }
            Log.Info($"fps atlas {_lgAtlas.Count}: {string.Join(" | ", _lgAtlas.Values.Select(x => $"{x.Items.Count} items {x.Root.Size.X:0}x{x.Root.Size.Y:0}"))}");
            var lvs = all.Select(x => x.Value.Live!).ToList();
            async Task Tl(string n, Func<Task> act)
            {
                MarkInput(); await Task.Delay(300);
                var c0 = Cpu(); long q0 = Stopwatch.GetTimestamp();
                int gc0 = GC.CollectionCount(0);
                string r = await Q(act);
                var c1 = Cpu(); List<long> t; lock (rec.Times) t = rec.Times.Where(x => x >= q0).ToList();
                var bins = new int[12]; foreach (var x in t) { int k = (int)(FrameRecorder.QpcMs(x - q0) / 60); if (k < 12) bins[k]++; }
                Log.Info($"fps ab {n}: {r} | per60ms {string.Join(" ", bins)} (7.2 full) gc {GC.CollectionCount(0) - gc0} | cpu {string.Join(" ", c1.Select(x => (x.Key, V: x.Value - c0.GetValueOrDefault(x.Key))).OrderByDescending(x => x.V).Take(4).Select(x => $"{x.Key}:{x.V / Math.Max(1, t.Count):0.0}ms/f"))}");
            }
            async Task Round(string n, Func<KeyValuePair<SpriteVisual, GlassLayer>, bool>? hide, bool cards = true, bool home = true)
            {
                await Tl(n + " open", async () => { HdOpen(p); await Task.Delay(600); });
                await Task.Delay(1800);
                if (_hd is not { } hd) return;
                HdNoCull = hide != null;
                int on = 0; foreach (var x in _glass) if (x.Value.Live is { } lv) { if (hide?.Invoke(x) == true) lv.Visible = false; else if (hide != null && !lv.Visible && x.Value.Rw == rw && x.Value.Src == null && hd.Page == p) { bool under = false; for (Visual? v = x.Key; v != null; v = v.Parent) if (v == hd.Root) under = true; if (!under) lv.Visible = true; } if (lv.Visible) on++; }
                if (!cards) hd.Body.IsVisible = false; if (!home) { p.Content.Opacity = 0; rw.Ui.Opacity = 0; }
                await Task.Delay(200);
                await Tl($"{n} close (on {on})", async () => { HdClose(); await Task.Delay(600); });
                HdNoCull = false; await Task.Delay(1500); p.Content.Opacity = 1; rw.Ui.Opacity = 1;
                foreach (var x in _glass) if (x.Value.Live is { } lv && x.Value.Rw == rw) lv.Visible = true;
            }
            async Task Keyed(string n, Action<HdState>? prep)
            {
                MarkInput(); HdOpen(p); await Task.Delay(700); for (int i = 0; i < 3; i++) { Move(Direction.Down); await Task.Delay(350); } for (int i = 0; i < 3; i++) { Move(Direction.Up); await Task.Delay(350); }
                if (_hd is not { } hd) return;
                Log.Info($"fps atlas {string.Join(" | ", _lgAtlas.Values.Select(x => $"{x.Items.Count} items, on {x.Items.Count(i => i.Visible)}, {x.Root.Size.X:0}x{x.Root.Size.Y:0}"))} y {hd.ScrollY} rows {hd.Rows.Count(r => r.Shown)} x {hd.XCc} {hd.XQv}");
                prep?.Invoke(hd); if (prep != null) await Task.Delay(250);
                await Tl(n + " close", async () => { HdClose(); await Task.Delay(700); });
                HdNoCull = false; await Task.Delay(1500);
            }
            void Mode(bool cuts, bool lite, int max = 12)
            {
                LgRingCutsOn = cuts; LgMoveLiteOn = lite; LgRingMax = max;
                foreach (var x in _glass.ToList()) if (x.Value.Live is { } l && x.Value.Rw is { } xr && x.Key.Parent is ContainerVisual host) { bool v = l.Visible; LgSyncLive(x.Value, x.Key, host, xr); x.Value.Live!.Visible = v; }
            }
            await Keyed("warm", null);
            foreach (bool ta in new[] { false, true, false, true }) { LgDbgTrackAll = ta; Mode(true, false); await Task.Delay(400); await Keyed($"track all {ta}", null); }
            LgDbgTrackAll = false;
            Mode(true, false);
            // 静止的壁纸上：40 圈（当标准答案）、原来的 12 圈、新的分法
            var ws = G.Surface((int)CsW, (int)CsH);
            using (var ds = Microsoft.Graphics.Canvas.UI.Composition.CanvasComposition.CreateDrawingSession(ws)) { ds.Clear(Microsoft.UI.Colors.Gray); ds.DrawImage(rw.Sharp!); }
            var still = G.Sprite(G.C.CreateSurfaceBrush(ws), relative: false); still.Size = new System.Numerics.Vector2(CsW, CsH); rw.Back.Children.InsertAtTop(still);
            await Task.Delay(600);
            async Task Three(string n)
            {
                Mode(false, false, 40); await Task.Delay(700); await Still(n + "true");
                Mode(false, false); await Task.Delay(500); await Still(n + "old");
                Mode(true, false); await Task.Delay(500); await Still(n + "new");
            }
            await Three("h-"); HdOpen(p); await Task.Delay(800); for (int i = 0; i < 2; i++) { Move(Direction.Down); await Task.Delay(600); }
            await Task.Delay(1500); await Three("d-");
            rec.StopCount();
        }
        catch (Exception ex) { Log.Error("fpsab", ex); }
        rec.StopCount();
    }
}
