// 负一屏自测（--state=rechd，只读）：单行首页 ↓ 打开负一屏，焦点走控制中心、速览（锁进新闻 / 好友，不按第二下）、媒体，B 退回首页。
// 不进任何页面、不跳转；截图存到 %LOCALAPPDATA%\ClawLibrary\rec\hd-*。
using ClawLibrary.Engine;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    /// <summary>实时液态玻璃自测（--state=reclg）：首页静止截一张，往右换两张卡录背景淡入时的玻璃，再停住截图。</summary>
    internal async Task RecLgAsync()
    {
        await Task.Delay(3500);
        string dir = Path.Combine(App.CacheDir, "rec");
        async Task Still(string name)
        {
            await Task.Delay(900);
            var r = new FrameRecorder { Full = true };
            if (!r.Start(HostWindow)) return;
            await Task.Delay(250);
            Log.Info($"reclg {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "lg-" + name), System.Diagnostics.Stopwatch.GetTimestamp())} frames");
        }
        try
        {
            Log.Info($"reclg glass={RwGlass} live={LgLiveOn} panels={_glass.Count} livepanels={_glass.Values.Count(g => g.Live != null)}");
            await Still("a");
            var r = new FrameRecorder { Full = true };
            if (r.Start(HostWindow))
            {
                long m = System.Diagnostics.Stopwatch.GetTimestamp();
                await Task.Delay(100);
                Move(Direction.Right);
                await Task.Delay(700);
                Log.Info($"reclg switch: {await r.StopAndSaveAsync(Path.Combine(dir, "lg-switch"), m)} frames");
            }
            await Still("b");
            Move(Direction.Right); await Task.Delay(1500);
            await Still("c");
            Move(Direction.Left); await Task.Delay(300); Move(Direction.Left); await Task.Delay(1500);
        }
        catch (Exception ex) { Log.Error("reclg", ex); }
        Log.Info("reclg done");
    }

    /// <summary>首页 ↓ 进负一屏时录玻璃（--state=reclgd）：成就面板跟着首页内容推上去时里面的画面；负一屏里右上顶栏取到的画面；滚到媒体排再看一次。</summary>
    internal async Task RecLgDownAsync()
    {
        await Task.Delay(3500);
        string dir = Path.Combine(App.CacheDir, "rec");
        async Task Still(string name)
        {
            await Task.Delay(700);
            var r = new FrameRecorder { Full = true };
            if (!r.Start(HostWindow)) return;
            await Task.Delay(250);
            Log.Info($"reclgd {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "lgd-" + name), System.Diagnostics.Stopwatch.GetTimestamp())} frames");
        }
        try
        {
            Log.Info($"reclgd glass={RwGlass} rgb={LgRgbOn} panels={_glass.Count} live={_glass.Values.Count(g => g.Live != null)}");
            for (int k = 0; k < 4 && _cs?.Page is { Tab: not 0 }; k++) { CsSwitchTab(-1); await Task.Delay(1500); }
            if (_cs?.Page is not { Style: HomeStyle.Row, Tab: 0 }) { Log.Info("reclgd: not row home"); return; }
            await Task.Delay(1500);   // 12-04：停在首页当前那张卡上（不再挪到赛博朋克，jinyu 以为背景变红了）
            await Still("home");
            var rec = new FrameRecorder { Full = true };
            if (rec.Start(HostWindow))
            {
                long m = System.Diagnostics.Stopwatch.GetTimestamp();
                await Task.Delay(100);
                Move(Direction.Down);
                await Task.Delay(900);
                Log.Info($"reclgd slide: {await rec.StopAndSaveAsync(Path.Combine(dir, "lgd-slide"), m)} frames");
            }
            else { Move(Direction.Down); await Task.Delay(900); }
            await Still("down");
            Move(Direction.Down); await Task.Delay(500); Move(Direction.Down); await Task.Delay(900);
            await Still("media");
            Move(Direction.Up); await Task.Delay(400); Move(Direction.Up); await Task.Delay(400); Move(Direction.Up); await Task.Delay(400);
            await Task.Delay(600);
            var rc = new FrameRecorder { Full = true };
            if (rc.Start(HostWindow))
            {
                long m = System.Diagnostics.Stopwatch.GetTimestamp();
                await Task.Delay(100);
                Back();
                await Task.Delay(800);
                Log.Info($"reclgd close: {await rc.StopAndSaveAsync(Path.Combine(dir, "lgd-close"), m)} frames");
            }
            else { Back(); await Task.Delay(800); }
            await Task.Delay(700);
        }
        catch (Exception ex) { Log.Error("reclgd", ex); }
        Log.Info("reclgd done");
    }

    /// <summary>往下滑那部分的帧数（--state=reclgdfps）：每种玻璃做法各开 / 关三次，数滑动那 0.9 秒里的帧。</summary>
    /// <summary>12-05 往下滑卡顿：各部分开 / 关各量三遍（帧率、最长帧间隔、超过 25 ms 的次数），找出开销在哪。</summary>
    /// <summary>量停在下面时 GPU 占用（外面用性能计数器按时间对）：首页 10 s → 下面不保温 10 s → 下面保温 10 s。</summary>
    internal async Task LgStayAsync()
    {
        await Task.Delay(3500);
        try
        {
            for (int k = 0; k < 4 && _cs?.Page is { Tab: not 0 }; k++) { CsSwitchTab(-1); await Task.Delay(1500); }
            if (_cs?.Page is not { Style: HomeStyle.Row, Tab: 0 }) return;
            await Task.Delay(3000);
            // 滑动时的 GPU 占用：新画法 / 旧画法各连续上下滚 10 s（外面按时间对性能计数器）
            async Task Churn(string name)
            {
                Move(Direction.Down); await Task.Delay(2500);
                Log.Info("lggpu " + name);
                var until = DateTime.Now.AddSeconds(10);
                bool dn = true;
                while (DateTime.Now < until) { Move(dn ? Direction.Down : Direction.Up); dn = !dn; await Task.Delay(400); }
                Log.Info("lggpu " + name + " end");
                Back(); await Task.Delay(2500);
            }
            await Churn("strips");
            LgRingStripsOn = false; LgRingT2DOn = false; await Churn("fused"); LgRingStripsOn = true; LgRingT2DOn = true;
            Log.Info("lgstay home");
            await Task.Delay(10000);
            Move(Direction.Down); await Task.Delay(2000);
            Log.Info("lgstay cold");
            await Task.Delay(10000);
            HdDbgWarm = true; if (_hd != null) HdWarm(_hd, true);
            Log.Info("lgstay warm");
            await Task.Delay(10000);
            Log.Info("lgstay end");
            Back(); HdDbgWarm = false;
        }
        catch (Exception ex) { Log.Error("lgstay", ex); }
    }

    /// <summary>12-05 jinyu：从首页一路按 ↓ 到相册那排，焦点框没贴合——按不同快慢连按，停稳后录一张、记下框和卡片的位置。</summary>
    internal async Task RecMdAsync()
    {
        await Task.Delay(3500);
        string dir = Path.Combine(App.CacheDir, "rec");
        try
        {
            for (int k = 0; k < 4 && _cs?.Page is { Tab: not 0 }; k++) { CsSwitchTab(-1); await Task.Delay(1500); }
            if (_cs?.Page is not { Style: HomeStyle.Row, Tab: 0 }) return;
            await Task.Delay(2500);
            foreach (int gap in new[] { 20, 0, 60 })
            {
                for (int i = 0; i < 4; i++) { Move(Direction.Down); await Task.Delay(gap); }
                await Task.Delay(1800);
                if (_hd is { } hd)
                {
                    var r = HdRect(hd);
                    var c = hd.Cur;
                    Log.Info($"recmd gap {gap}: zone {hd.Zone} idx {hd.Idx[3]} md {hd.Md.Count} shots {hd.Shots.Count} scroll {hd.ScrollY} rect {r.X:0},{r.Y:0} {r.W:0}x{r.H:0} | cur W {c.W:0.#} H {c.H:0.#} to {c.To.X:0.#},{c.To.Y:0.#} glow off {c.Glow.Offset.X:0.#},{c.Glow.Offset.Y:0.#} scale {c.Glow.Scale.X:0.###},{c.Glow.Scale.Y:0.###} size {c.Glow.Size.X:0}x{c.Glow.Size.Y:0} | body {hd.Body.Offset.Y:0} rowmd {hd.RowMd.Offset.X:0},{hd.RowMd.Offset.Y:0}");
                }
                var rc = new FrameRecorder { Full = true };
                if (rc.Start(HostWindow)) { await Task.Delay(250); await rc.StopAndSaveAsync(Path.Combine(dir, "md-" + gap), System.Diagnostics.Stopwatch.GetTimestamp()); }
                Back(); await Task.Delay(2000);
            }
        }
        catch (Exception ex) { Log.Error("recmd", ex); }
        Log.Info("recmd done");
    }

    /// <summary>首页停着不动时 GPU 占用拆开看（外面按时间对性能计数器）：照常 → 藏掉实时玻璃 → 再停掉焦点框流光 → 都恢复。</summary>
    internal async Task LgIdleAsync()
    {
        await Task.Delay(3500);
        try
        {
            for (int k = 0; k < 4 && _cs?.Page is { Tab: not 0 }; k++) { CsSwitchTab(-1); await Task.Delay(1500); }
            if (_cs?.Page is not { Style: HomeStyle.Row, Tab: 0 }) return;
            await Task.Delay(3000);
            var c = new FrameRecorder { CountOnly = true }; c.Start(HostWindow);
            async Task Phase(string name) { long q0 = System.Diagnostics.Stopwatch.GetTimestamp(); Log.Info("lgidle " + name); await Task.Delay(8000); var sl = c.Slice(q0, System.Diagnostics.Stopwatch.GetTimestamp()); Log.Info($"lgidle {name} fps {sl.Fps:0} gaps {sl.Long}"); }
            await Phase("normal");
            foreach (var g in _glass.Values) if (g.Live != null) g.Live.Root.IsVisible = false;
            await Phase("noglass");
            var flows = new List<Microsoft.UI.Composition.CompositionPropertySet>();
            if (_cs?.Page?.Rw?.FlowProps is { } fp) { fp.StopAnimation("a"); flows.Add(fp); }
            await Phase("noglass-noflow");
            foreach (var g in _glass.Values) if (g.Live != null) g.Live.Root.IsVisible = true;
            await Phase("noflow");
            _bnClock?.StopAnimation("t");
            await Phase("noflow-nodrift");
            c.StopCount();
        }
        catch (Exception ex) { Log.Error("lgidle", ex); }
        Log.Info("lgidle done");
    }

    /// <summary>12-05 焦点框挪出组件层以后：首页、开菜单（整层模糊）、关菜单、往下滑途中、切页，各录一下看框在不在该在的地方。</summary>
    internal async Task RecCur2Async()
    {
        await Task.Delay(3500);
        string dir = Path.Combine(App.CacheDir, "rec");
        async Task Still(string name) { var r = new FrameRecorder { Full = true }; if (!r.Start(HostWindow)) return; await Task.Delay(200); await r.StopAndSaveAsync(Path.Combine(dir, "cur-" + name), System.Diagnostics.Stopwatch.GetTimestamp()); }
        async Task Clip(string name, Action act, int ms) { var r = new FrameRecorder { Full = false }; if (!r.Start(HostWindow)) { act(); await Task.Delay(ms); return; } long m = System.Diagnostics.Stopwatch.GetTimestamp(); act(); await Task.Delay(ms); await r.StopAndSaveAsync(Path.Combine(dir, "cur-" + name), m); }
        try
        {
            for (int k = 0; k < 4 && _cs?.Page is { Tab: not 0 }; k++) { CsSwitchTab(-1); await Task.Delay(1500); }
            if (_cs?.Page is not { Style: HomeStyle.Row, Tab: 0 } p) return;
            await Task.Delay(2500);
            await Still("home");
            RmShow(p); await Task.Delay(900); await Still("menu");
            Back(); await Task.Delay(900); await Still("aftermenu");
            await Clip("slide", () => Move(Direction.Down), 500);
            Back(); await Task.Delay(1500);
            await Clip("tab", () => CsSwitchTab(1), 600);
            await Task.Delay(800); await Still("tab1");
            CsSwitchTab(-1); await Task.Delay(1500); await Still("back");
        }
        catch (Exception ex) { Log.Error("reccur", ex); }
        Log.Info("reccur done");
    }

    internal async Task LgProfAsync()
    {
        await Task.Delay(3500);
        try
        {
            for (int k = 0; k < 4 && _cs?.Page is { Tab: not 0 }; k++) { CsSwitchTab(-1); await Task.Delay(1500); }
            if (_cs?.Page is not { Style: HomeStyle.Row, Tab: 0 }) return;
            await Task.Delay(2500);
            Log.Info($"lgprof video={_ah != null} glass={RwGlass} rgb={LgRgbOn}");
            FrameRecorder? one = null;
            async Task<(double fps, string gap, int lg)> Seg(Func<Task> act)
            {
                if (one != null)
                {
                    long q0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    bool on1 = true; double ui1 = 0, ui1At = 0;
                    async Task Beat1() { long last = System.Diagnostics.Stopwatch.GetTimestamp(); while (on1) { await Task.Delay(4); long now = System.Diagnostics.Stopwatch.GetTimestamp(); double g = FrameRecorder.QpcMs(now - last); if (g > ui1) { ui1 = g; ui1At = FrameRecorder.QpcMs(now - q0); } last = now; } }
                    var b1 = Beat1();
                    await act();
                    on1 = false; await b1;
                    var sl = one.Slice(q0, System.Diagnostics.Stopwatch.GetTimestamp());
                    return (sl.Fps, $"{sl.Gaps} ui {ui1:0}@{ui1At:0}", sl.Long);
                }
                var c = new FrameRecorder { CountOnly = true };
                if (!c.Start(HostWindow)) return (0, "", 0);
                // UI 线程心跳：量这一段里 UI 线程最长被占住多久
                bool on = true; double ui = 0, uiAt = 0; long u0 = System.Diagnostics.Stopwatch.GetTimestamp();
                async Task Beat() { long last = System.Diagnostics.Stopwatch.GetTimestamp(); while (on) { await Task.Delay(4); long now = System.Diagnostics.Stopwatch.GetTimestamp(); double g = FrameRecorder.QpcMs(now - last); if (g > ui) { ui = g; uiAt = FrameRecorder.QpcMs(now - u0); } last = now; } }
                var gcP = GC.GetTotalPauseDuration(); int g2 = GC.CollectionCount(2);
                var beat = Beat();
                await act();
                double dur = FrameRecorder.QpcMs(System.Diagnostics.Stopwatch.GetTimestamp() - u0) / 1000;
                on = false; await beat;
                int n = c.StopCount();
                return (n / dur, $"[{string.Join(" ", c.Gaps)}] ui {ui:0}@{uiAt:0}", c.LongGaps);
            }
            string dir = Path.Combine(App.CacheDir, "rec");
            async Task Run(string name)
            {
                // 先停在往下那部分录一张静帧（对比画面是否一样）
                Move(Direction.Down); await Task.Delay(2500);
                var r = new FrameRecorder { Full = true };
                if (r.Start(HostWindow)) { await Task.Delay(250); await r.StopAndSaveAsync(Path.Combine(dir, "lgp-" + name), System.Diagnostics.Stopwatch.GetTimestamp()); }
                Back(); await Task.Delay(1500);
                // 12-05：每段重开一次录像时，开录像后约 150 ms 总有一下 120 ms 的空帧（不动也有）——整轮只开一次录像，按时间切段
                one = new FrameRecorder { CountOnly = true };
                if (!one.Start(HostWindow)) one = null;
                await Task.Delay(1500);
                for (int i = 0; i < 3; i++)
                {
                    Log.Info("lgprof seg open");
                    var o = await Seg(async () => { Move(Direction.Down); await Task.Delay(900); });
                    Log.Info("lgprof seg scroll");
                    var s = await Seg(async () => { Move(Direction.Down); await Task.Delay(450); Move(Direction.Up); await Task.Delay(450); });
                    var stay = await Seg(async () => { await Task.Delay(900); });
                    Log.Info("lgprof seg close");
                    var c = await Seg(async () => { Back(); await Task.Delay(900); });
                    var idle = await Seg(async () => { await Task.Delay(900); });
                    Log.Info($"lgprof {name} #{i}: open {o.fps:0} fps max {o.gap} ms long {o.lg} | scroll {s.fps:0}/{s.gap}/{s.lg} | stay {stay.fps:0} | close {c.fps:0}/{c.gap}/{c.lg} | idle {idle.fps:0}/{idle.gap}");
                    await Task.Delay(400);
                }
                one?.StopCount(); one = null;
            }

            await Run("strips");
            LgRingStripsOn = false; LgRingT2DOn = false; await Run("fused"); LgRingStripsOn = true; LgRingT2DOn = true;
        }
        catch (Exception ex) { Log.Error("lgprof", ex); }
        Log.Info("lgprof done");
    }

    internal async Task RecLgDownFpsAsync()
    {
        await Task.Delay(3500);
        try
        {
            for (int k = 0; k < 4 && _cs?.Page is { Tab: not 0 }; k++) { CsSwitchTab(-1); await Task.Delay(1500); }
            if (_cs?.Page is not { Style: HomeStyle.Row, Tab: 0 }) return;
            await Task.Delay(1500);
            async Task Run(string name)
            {
                double open = 0, close = 0, rest = 0;
                for (int i = 0; i < 3; i++)
                {
                    var c = new FrameRecorder { CountOnly = true };
                    if (!c.Start(HostWindow)) return;
                    Move(Direction.Down); await Task.Delay(900);
                    open += c.StopCount() / 0.9;
                    c = new FrameRecorder { CountOnly = true };
                    if (!c.Start(HostWindow)) return;
                    Move(Direction.Down); await Task.Delay(450); Move(Direction.Up); await Task.Delay(450);
                    rest += c.StopCount() / 0.9;
                    c = new FrameRecorder { CountOnly = true };
                    if (!c.Start(HostWindow)) return;
                    Back(); await Task.Delay(900);
                    close += c.StopCount() / 0.9;
                    await Task.Delay(600);
                }
                Log.Info($"reclgdfps {name}: open {open / 3:0} fps, scroll {rest / 3:0} fps, close {close / 3:0} fps");
            }
            await Run("rgb");
            LgRgbMinSide = 10000; await Run("single");
            LgRgbMinSide = 100; LgLiveOn = false; await Run("baked");
            LgLiveOn = true;
        }
        catch (Exception ex) { Log.Error("reclgdfps", ex); }
        Log.Info("reclgdfps done");
    }

    /// <summary>成就面板 实时玻璃 vs 烘图玻璃 对比（--state=reclgab）：停在第 N 张有成就的卡上，各截一张。</summary>
    internal async Task RecLgAbAsync()
    {
        await Task.Delay(3500);
        string dir = Path.Combine(App.CacheDir, "rec");
        async Task Still(string name)
        {
            await Task.Delay(700);
            var r = new FrameRecorder { Full = true };
            if (!r.Start(HostWindow)) return;
            await Task.Delay(250);
            Log.Info($"reclgab {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "lgab-" + name), System.Diagnostics.Stopwatch.GetTimestamp())} frames");
        }
        void Repaint()
        {
            if (_cs?.Page is not { } page) return;
            if (_ri.TryGetValue(page, out var ri)) { ri.Key = ""; RiFollow(page, 0); }
            RwPaintPanels(page);
        }
        try
        {
            for (int k = 0; k < 4 && _cs?.Page is { Tab: not 0 }; k++) { CsSwitchTab(-1); await Task.Delay(1500); }
            if (_cs?.Page is not { Style: HomeStyle.Row, Tab: 0 } p) { Log.Info("reclgab: not home"); return; }
            int steps = int.TryParse(Environment.GetEnvironmentVariable("LGAB_STEPS"), out var s) ? s : 4;
            for (int i = 0; i < steps; i++) { Move(Direction.Right); await Task.Delay(350); }
            await Task.Delay(3500);
            Log.Info($"reclgab card={p.Items[p.Sel].Title}");
            async Task Fps(string name)
            {
                var c = new FrameRecorder { CountOnly = true };
                if (!c.Start(HostWindow)) return;
                await Task.Delay(3000);
                Log.Info($"reclgab fps {name}: {c.StopCount() / 3.0:0.0}");
            }
            await Still("live");
            await Fps("live");
            LgSharedOn = true; Repaint(); await Task.Delay(2000); await Fps("live-shared");
            LgSharedOn = false; Repaint(); await Task.Delay(2000);
            LgRgbMinSide = 10000; Repaint(); await Task.Delay(2000); await Fps("fitted-single-all");
            LgRgbMinSide = 0; Repaint(); await Task.Delay(2000); await Fps("rgb-all");
            LgRgbMinSide = 100; LgRgbOn = false; Repaint(); await Task.Delay(2000); await Fps("old-rings");
            LgRgbOn = true; LgDbgFx = 1; Repaint(); await Task.Delay(2000); await Fps("rgb-noblur");
            LgDbgFx = 2; Repaint(); await Task.Delay(2000); await Fps("rgb-nofx");
            LgDbgFx = 0; LgLiveOn = false; Repaint(); await Task.Delay(2000); await Fps("baked-pre");
            LgLiveOn = true; Repaint(); await Task.Delay(2000);
            LgLiveOn = false; Repaint(); await Task.Delay(2500);
            await Still("baked");
            await Fps("baked");
            LgLiveOn = true; Repaint(); await Task.Delay(2000);
            await Still("live2");
            for (int i = 0; i < steps; i++) { Move(Direction.Left); await Task.Delay(300); }
        }
        catch (Exception ex) { Log.Error("reclgab", ex); }
        Log.Info("reclgab done");
    }

    /// <summary>
    /// 12-05 一页 + 无极滑动 + 唯一焦点（--state=rec1p）：↓ 到控制中心 / 速览 / 媒体，↑ 回去，各录一段、截一张；
    /// 记首页焦点卡的缩放、光台和焦点框的不透明度（焦点在下面时必须都收起来）。
    /// </summary>
    internal async Task RecOnePageAsync()
    {
        await Task.Delay(3500);
        string dir = Path.Combine(App.CacheDir, "rec");
        void Note(string at)
        {
            if (_cs?.Page is not { } p || p.Rw is not { } rw) return;
            float scale = p.Cases.TryGetValue(p.Sel, out var c) ? c.Root.Scale.X : -1;
            float pool = _ri.TryGetValue(p, out var ri) ? ri.Pool.Opacity : -1;
            Log.Info($"rec1p {at}: zone {_hd?.Zone} scroll {_hd?.ScrollY:0} | card scale {scale:0.###} pool {pool:0.##} cursor {rw.Glow.Opacity:0.##}/{rw.Line.Opacity:0.##} | content {p.Content.Offset.Y:0}");
        }
        async Task Still(string name)
        {
            await Task.Delay(900);
            Note(name);
            var r = new FrameRecorder { Full = true };
            if (!r.Start(HostWindow)) return;
            await Task.Delay(250);
            Log.Info($"rec1p {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "op-" + name), System.Diagnostics.Stopwatch.GetTimestamp())} frames");
        }
        async Task Rec(string name, Func<Task> act, int tail)
        {
            var r = new FrameRecorder();
            if (!r.Start(HostWindow)) { await act(); await Task.Delay(tail); return; }
            long m = System.Diagnostics.Stopwatch.GetTimestamp();
            await Task.Delay(120);
            await act();
            await Task.Delay(tail);
            Log.Info($"rec1p {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "op-" + name), m)} frames");
        }
        async Task Keys(params (Direction D, int Ms)[] steps) { foreach (var (d, ms) in steps) { Move(d); await Task.Delay(ms); } }
        try
        {
            for (int k = 0; k < 4 && _cs?.Page is { Tab: not 0 }; k++) { CsSwitchTab(-1); await Task.Delay(1500); }
            if (_cs?.Page is not { Style: HomeStyle.Row, Tab: 0 }) { Log.Info("rec1p: not row home"); return; }
            await Keys((Direction.Right, 400));
            await Still("home");
            await Rec("open", () => Keys((Direction.Down, 50)), 800);
            await Task.Delay(3000);
            await Still("cc");
            await Rec("toqv", () => Keys((Direction.Down, 50)), 700);
            await Still("qv");
            await Rec("tomd", () => Keys((Direction.Down, 50)), 700);
            await Still("md");
            await Rec("upqv", () => Keys((Direction.Up, 50)), 700);
            await Still("upqv");
            await Rec("upcc", () => Keys((Direction.Up, 50)), 700);
            await Still("upcc");
            await Rec("close", () => Keys((Direction.Up, 50)), 800);
            await Still("closed");
            // 连按：一路按到底再一路按回来
            await Rec("hold", () => Keys((Direction.Down, 90), (Direction.Down, 90), (Direction.Down, 90), (Direction.Up, 90), (Direction.Up, 90), (Direction.Up, 90)), 900);
            await Still("afterhold");
            // 帧率：开 / 往下 / 回去
            var fr = new FrameRecorder { CountOnly = true };
            if (fr.Start(HostWindow))
            {
                long q0 = System.Diagnostics.Stopwatch.GetTimestamp();
                Move(Direction.Down); await Task.Delay(800);
                long q1 = System.Diagnostics.Stopwatch.GetTimestamp();
                Move(Direction.Down); await Task.Delay(700);
                Move(Direction.Down); await Task.Delay(700);
                long q2 = System.Diagnostics.Stopwatch.GetTimestamp();
                Back(); await Task.Delay(900);
                long q3 = System.Diagnostics.Stopwatch.GetTimestamp();
                fr.StopCount();
                var a = fr.Slice(q0, q1); var b = fr.Slice(q1, q2); var c = fr.Slice(q2, q3);
                Log.Info($"rec1p fps open {a.Fps:0} {a.Gaps} | down {b.Fps:0} {b.Gaps} | close {c.Fps:0} {c.Gaps}");
            }
        }
        catch (Exception ex) { Log.Error("rec1p", ex); }
        Log.Info("rec1p done");
    }

    /// <summary>商店几排（--state=recstore）：↓ 一路到底，每排截一张；打折那排往右两张；滚动帧率。</summary>
    internal async Task RecStoreAsync()
    {
        await Task.Delay(3500);
        string dir = Path.Combine(App.CacheDir, "rec");
        async Task Still(string name)
        {
            await Task.Delay(900);
            Log.Info($"recstore {name}: zone {_hd?.Zone} idx {(_hd is { } h ? h.Idx[Math.Min(h.Zone, h.Idx.Length - 1)] : -1)} scroll {_hd?.ScrollY:0} end {_hd?.End:0}");
            var r = new FrameRecorder { Full = true };
            if (!r.Start(HostWindow)) return;
            await Task.Delay(250);
            await r.StopAndSaveAsync(Path.Combine(dir, "st-" + name), System.Diagnostics.Stopwatch.GetTimestamp());
        }
        try
        {
            for (int k = 0; k < 4 && _cs?.Page is { Tab: not 0 }; k++) { CsSwitchTab(-1); await Task.Delay(1500); }
            if (_cs?.Page is not { Style: HomeStyle.Row, Tab: 0 }) { Log.Info("recstore: not row home"); return; }
            Move(Direction.Down); await Task.Delay(8000);   // 商店数据第一次读
            if (_hd is { } hd0) Log.Info($"recstore rows: {string.Join(", ", hd0.Rows.Select(r => $"{r.Kind}={(r.Shown ? r.Cards.Count : 0)}@{r.Y:0}"))} end {hd0.End:0}");
            Move(Direction.Down); await Task.Delay(400); Move(Direction.Down); await Task.Delay(400);
            await Still("md");
            for (int i = 0; i < 4; i++) { Move(Direction.Down); await Still("row" + i); }
            Move(Direction.Up); Move(Direction.Up); await Task.Delay(700);
            Move(Direction.Right); await Task.Delay(300); Move(Direction.Right); await Still("right2");
            Move(Direction.Down); await Task.Delay(300); Move(Direction.Down);
            await Still("bump");
            var fr = new FrameRecorder { CountOnly = true };
            if (fr.Start(HostWindow))
            {
                long q0 = System.Diagnostics.Stopwatch.GetTimestamp();
                for (int i = 0; i < 6; i++) { Move(Direction.Up); await Task.Delay(500); }
                long q1 = System.Diagnostics.Stopwatch.GetTimestamp();
                for (int i = 0; i < 6; i++) { Move(Direction.Down); await Task.Delay(500); }
                long q2 = System.Diagnostics.Stopwatch.GetTimestamp();
                fr.StopCount();
                var a = fr.Slice(q0, q1); var b = fr.Slice(q1, q2);
                Log.Info($"recstore fps up {a.Fps:0} {a.Gaps} | down {b.Fps:0} {b.Gaps}");
            }
            Back(); await Task.Delay(900);
        }
        catch (Exception ex) { Log.Error("recstore", ex); }
        Log.Info("recstore done");
    }

    internal async Task RecHdAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        async Task Still(string name)
        {
            await Task.Delay(900);
            var r = new FrameRecorder { Full = true };
            if (!r.Start(HostWindow)) return;
            await Task.Delay(250);
            Log.Info($"rechd {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "hd-" + name), System.Diagnostics.Stopwatch.GetTimestamp())} frames");
        }
        async Task Rec(string name, Func<Task> act, int tail)
        {
            var r = new FrameRecorder();
            if (!r.Start(HostWindow)) { await act(); await Task.Delay(tail); return; }
            long m = System.Diagnostics.Stopwatch.GetTimestamp();
            await Task.Delay(120);
            await act();
            await Task.Delay(tail);
            Log.Info($"rechd {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "hd-" + name), m)} frames");
        }
        async Task Keys(params (Direction D, int Ms)[] steps) { foreach (var (d, ms) in steps) { Move(d); await Task.Delay(ms); } }
        try
        {
            if (_cs?.Page is not { Style: HomeStyle.Row }) { Log.Info("rechd: not row home"); return; }
            await Rec("open", () => Keys((Direction.Down, 50)), 900);
            await Task.Delay(4000);   // 新闻 / 好友 / 截图读完
            await Still("cc");
            Activate(); await Task.Delay(1800);
            await Still("perf");
            Back(); await Task.Delay(1500);
            await Still("back-from-perf");
            await Rec("ccrow", () => Keys((Direction.Right, 260), (Direction.Right, 260), (Direction.Right, 260), (Direction.Right, 400)), 400);
            await Still("ccend");
            await Keys((Direction.Left, 200), (Direction.Left, 200), (Direction.Left, 200), (Direction.Left, 300));
            await Rec("toqv", () => Keys((Direction.Down, 500)), 300);
            await Still("qv-news");
            await Rec("locknews", async () => { Activate(); await Task.Delay(400); await Keys((Direction.Down, 300), (Direction.Down, 300)); }, 300);
            await Still("news-locked");
            Back(); await Task.Delay(400);
            await Keys((Direction.Right, 400));
            Activate(); await Task.Delay(300);
            await Keys((Direction.Down, 250), (Direction.Down, 250), (Direction.Down, 250), (Direction.Down, 250), (Direction.Down, 250), (Direction.Down, 250));
            await Still("friends-locked");
            Back(); await Task.Delay(300);
            await Keys((Direction.Right, 300), (Direction.Right, 300));
            await Still("qv-disk");
            await Keys((Direction.Right, 300));
            Activate(); await Task.Delay(300);
            await Still("ach-locked");
            Activate(); await Task.Delay(2500);
            await Still("ach-page");
            Back(); await Task.Delay(800);
            Back(); await Task.Delay(300);
            await Rec("tomedia", () => Keys((Direction.Down, 500)), 300);
            await Still("media");
            Activate(); await Task.Delay(2500);
            await Still("album");
            Back(); await Task.Delay(1500);
            await Still("back-from-album");
            await Rec("up", () => Keys((Direction.Up, 400), (Direction.Up, 400), (Direction.Up, 400)), 300);
            await Still("tabs");
            await Rec("close", () => { Back(); return Task.CompletedTask; }, 900);
            await Still("home");
        }
        catch (Exception ex) { Log.Error("rechd", ex); }
        Log.Info("rechd done");
    }
}
