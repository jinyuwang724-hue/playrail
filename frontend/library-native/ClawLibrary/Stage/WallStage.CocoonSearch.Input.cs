// 搜索框里直接打字（12-22 jinyu：不要另弹输入卡；光标要闪，一眼看出正在输入）。
// 真正收键盘 / 输入法的是盖在搜索框上的透明 TextBox：系统自带的光标只有 1 px，闪 5 秒就停（系统的 CaretTimeout），颜色也不能改，
// 所以文字、输入法拼写下划线、选中底色和光标都自己画在一层小画布上，光标主题色、有焦点就一直闪，打字时常亮。
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private const float SrTextX = CaX + 116, SrTextW = CaW - 300, SrFont = 36, SrPadX = 8, SrCaretW = 4, SrCaretH = 48;

    private TextBox? _srBox;
    private SrState? _srState;
    private SpriteVisual? _srText, _srCaret;
    private CompositionDrawingSurface? _srSurf;
    private float _srScroll;
    private DispatcherTimer? _srBlink;
    private bool _srCaretOn, _srComposing;
    private (int Start, int Length) _srComp;

    private bool SrTyping(SrState s) => _srState == s;

    /// <summary>开始（或接着）在搜索框里打字：光标停在末尾，叫出屏幕键盘。</summary>
    private void SrEdit(SrState s)
    {
        if (_rs is not { } rs || rs.Item.Id != "__search" || _cs == null) return;
        SrEnsureBox();
        var box = _srBox!;
        if (_srState != s)
        {
            _srState = s;
            _srComposing = false;
            _srComp = default;
            _srScroll = 0;
            box.Text = s.Query;
            var o = _cs.Root.Offset;
            float k = _cs.K;
            box.FontSize = SrFont * k;
            box.Width = SrTextW * k;
            box.Height = SrFieldH * k;
            box.Padding = new Thickness(0, (SrFieldH - SrCaretH) / 2 * k, 0, 0);
            Canvas.SetLeft(box, o.X + SrTextX * k);
            Canvas.SetTop(box, o.Y + CaTop * k);
            box.Visibility = Visibility.Visible;
            SrEnsureVisuals(rs);
            _srText!.IsVisible = true;
            SrPaintText();
            RsPaint(rs);
        }
        // 等这次点按 / 按键处理完再给焦点（同 FocusTextBox），但不全选
        _dq.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_srState != s) return;
            if (box.FocusState == FocusState.Unfocused) { box.Focus(FocusState.Programmatic); box.Select(box.Text.Length, 0); }
            else ShowTouchKeyboard();
        });
    }

    /// <summary>停止打字：收键盘，字和结果留着。调用的地方负责重画。</summary>
    private void SrStop()
    {
        if (_srState is not { } s || _srBox is not { } box) return;
        SrSearch(s, box.Text);   // 输入法还没上屏的字也算进去
        _srState = null;
        SrCaretShow(false);
        if (_srText != null) _srText.IsVisible = false;
        box.Visibility = Visibility.Collapsed;
        _rootEl.Focus(FocusState.Programmatic);
    }

    private void SrClosed()
    {
        bool typing = _srState != null;
        var (text, surf) = (_srText, _srSurf);
        SrStop();
        if (typing && text != null) text.IsVisible = true;   // 面板淡出时字还在
        _srText = _srCaret = null;
        _srSurf = null;
        After(400, () => surf?.Dispose());
    }

    private bool SrCaretStep(int d)
    {
        if (_srBox is not { } box) return false;
        int to = box.SelectionStart + (d > 0 ? box.SelectionLength : 0) + d;
        if (_srComposing || to < 0 || to > box.Text.Length) return false;
        box.Select(to, 0);
        return true;
    }

    private void SrEnsureBox()
    {
        if (_srBox != null) return;
        var box = _srBox = new TextBox
        {
            Opacity = 0,
            MinHeight = 0, MinWidth = 0, BorderThickness = new Thickness(0),
            TextWrapping = TextWrapping.NoWrap, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false,
            FontFamily = new FontFamily(RwCjk), FontWeight = new(500),
            Visibility = Visibility.Collapsed,
        };
        box.Loaded += (_, _) =>
        {
            if (FindChild(box, "DeleteButton") is FrameworkElement x) { x.MaxWidth = 0; x.Opacity = 0; x.IsHitTestVisible = false; }
        };
        box.PreviewKeyDown += (_, e) =>
        {
            if (_srComposing || _srState == null) return;   // 回车 / 方向键 / Esc 先归输入法
            switch (e.Key)
            {
                case Windows.System.VirtualKey.Enter: e.Handled = true; RsActivate(); break;
                case Windows.System.VirtualKey.Down: e.Handled = true; RsMove(Engine.Direction.Down); break;
                case Windows.System.VirtualKey.Escape: e.Handled = true; RsBack(); break;
            }
        };
        box.TextCompositionStarted += (_, e) => { _srComposing = true; _srComp = (e.StartIndex, e.Length); };
        box.TextCompositionChanged += (_, e) => { _srComp = (e.StartIndex, e.Length); SrPaintText(); };
        box.TextCompositionEnded += (_, _) => { _srComposing = false; _srComp = default; SrTextChanged(); };
        box.TextChanged += (_, _) => SrTextChanged();
        box.SelectionChanged += (_, _) => SrPaintText();
        box.GotFocus += (_, _) => SrCaretShow(true);
        box.LostFocus += (_, _) => SrCaretShow(false);
        HookTouchKeyboard(box);
        _rootEl.Overlay.Children.Add(box);
    }

    private void SrTextChanged()
    {
        if (_srState is not { } s || _srBox == null) return;
        MarkInput();
        SrPaintText();
        if (!_srComposing) SrSearch(s, _srBox.Text);   // 拼音还没选字时不搜
    }

    // ---------------- 画 ----------------

    private void SrEnsureVisuals(RsState rs)
    {
        if (_srText != null) return;
        float w = SrTextW + SrPadX * 2, R = CsRaster;
        _srSurf = G.Surface((int)Math.Ceiling(w * R), (int)Math.Ceiling(SrFieldH * R));
        _srText = G.Sprite(G.C.CreateSurfaceBrush(_srSurf), relative: false);
        _srText.Size = new Vector2(w, SrFieldH);
        _srText.Offset = new Vector3(SrTextX - SrPadX, CaTop, 0);
        _srCaret = G.Sprite(G.Solid(CocoonPalette.Dark ? CocoonPalette.Current.Start : CocoonPalette.Current.Deep), relative: false);
        _srCaret.Size = new Vector2(SrCaretW, SrCaretH);
        _srCaret.Opacity = 0;
        var round = G.C.CreateRoundedRectangleGeometry();
        round.Size = _srCaret.Size;
        round.CornerRadius = new Vector2(SrCaretW / 2);
        _srCaret.Clip = G.C.CreateGeometricClip(round);
        _srText.Children.InsertAtTop(_srCaret);
        rs.Body.Children.InsertAtTop(_srText);
    }

    private static CanvasTextFormat SrFormat(bool trim) => new()
    {
        FontFamily = RwCjk, FontSize = SrFont, FontWeight = new(500), WordWrapping = CanvasWordWrapping.NoWrap,
        VerticalAlignment = CanvasVerticalAlignment.Center,
        TrimmingGranularity = trim ? CanvasTextTrimmingGranularity.Character : CanvasTextTrimmingGranularity.None,
        TrimmingSign = trim ? CanvasTrimmingSign.Ellipsis : CanvasTrimmingSign.None,
    };

    /// <summary>搜索框里的字（空着时是灰的「游戏名」）。打字时和停下后同一种画法，切换时字不跳。</summary>
    private static void SrDrawText(CanvasDrawingSession ds, string text, float x, float y, bool trim)
    {
        using var f = SrFormat(trim);
        ds.DrawText(text.Length == 0 ? "游戏名" : text, new Windows.Foundation.Rect(x, y, SrTextW, SrFieldH), text.Length == 0 ? RsSub : RmInk, f);
    }

    private void SrPaintText()
    {
        if (_srState == null || _srBox is not { } box || _srSurf == null || _srCaret == null) return;
        string text = box.Text;
        int a = Math.Clamp(box.SelectionStart, 0, text.Length), b = Math.Clamp(a + box.SelectionLength, a, text.Length);
        using var f = SrFormat(false);
        using var lay = new CanvasTextLayout(G.Device, text, f, SrTextW, SrFieldH);
        float X(int i) => text.Length == 0 ? 0 : i >= text.Length ? lay.GetCaretPosition(text.Length - 1, true).X : lay.GetCaretPosition(i, false).X;
        // 字比框长：横向滚到光标露出来
        float cx = X(b);
        _srScroll = Math.Clamp(_srScroll, Math.Max(0, cx - SrTextW), Math.Max(0, cx));
        _srScroll = Math.Min(_srScroll, Math.Max(0, X(text.Length) - SrTextW));
        float ox = SrPadX - _srScroll;
        using (var ds = CanvasComposition.CreateDrawingSession(_srSurf))
        {
            ds.Clear(Colors.Transparent);
            ds.Transform = Matrix3x2.CreateScale(CsRaster);
            var c = CocoonPalette.Current.Deep;
            if (b > a) ds.FillRoundedRectangle(ox + X(a), (SrFieldH - SrCaretH) / 2, X(b) - X(a), SrCaretH, 6, 6, Color.FromArgb(0x55, c.R, c.G, c.B));
            if (text.Length == 0) SrDrawText(ds, "", SrPadX, 0, trim: false);
            else ds.DrawTextLayout(lay, ox, 0, RmInk);
            if (_srComposing && _srComp.Length > 0)   // 输入法拼写中的字：下划线
            {
                int u = Math.Clamp(_srComp.Start, 0, text.Length), v = Math.Clamp(u + _srComp.Length, u, text.Length);
                ds.FillRectangle(ox + X(u), SrFieldH / 2 + 24, X(v) - X(u), 2, RmInk);
            }
        }
        _srCaret.Offset = new Vector3(ox + cx - (text.Length == 0 ? 6 : 1), (SrFieldH - SrCaretH) / 2, 0);
        if (box.FocusState != FocusState.Unfocused) SrCaretShow(true);   // 刚动过：先亮着，再接着闪
    }

    // ---------------- 光标 ----------------

    private void SrCaretShow(bool on)
    {
        if (_srBlink == null)
        {
            uint ms = GetCaretBlinkTime();   // 系统设成不闪（-1 / 0）也按 530 闪：这里靠它说明「正在输入」
            _srBlink = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms is 0 or > 2000 ? 530 : ms) };
            _srBlink.Tick += (_, _) => SrCaretSet(!_srCaretOn);
        }
        _srBlink.Stop();
        on &= _srState != null;
        SrCaretSet(on);
        if (on) _srBlink.Start();
    }

    private void SrCaretSet(bool on)
    {
        _srCaretOn = on;
        _srCaret?.StartAnimation("Opacity", CsS(on ? 1 : 0, on ? 1 : 90, Engine.Bezier.EaseOut));
    }

    [DllImport("user32.dll")] private static extern uint GetCaretBlinkTime();

    // ---------------- 自测（--state=recsearch，只读，不启动任何东西） ----------------

    internal async Task RecSearchAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        try
        {
            if (_cs?.Page is not { } p) throw new InvalidOperationException("no page");
            async Task Still(string name)
            {
                var r = new FrameRecorder { Full = true };
                if (!r.Start(HostWindow)) return;
                await Task.Delay(120);
                await r.StopAndSaveAsync(Path.Combine(dir, "search-" + name), System.Diagnostics.Stopwatch.GetTimestamp());
            }
            foreach (bool dark in new[] { false, true })
            {
                ProbeDark(dark);
                string t = dark ? "d-" : "l-";
                SrOpen(p); await Task.Delay(1200);
                var s = _srState;
                Log.Info($"recsearch {t} typing {s != null}, focus {_srBox?.FocusState}, old card {_rsEdPanel?.IsVisible == true}, old box {_rsEditing != null}");
                int flips = 0; bool last = _srCaretOn;
                for (int i = 0; i < 160; i++) { await Task.Delay(50); if (_srCaretOn != last) { flips++; last = _srCaretOn; } }
                Log.Info($"recsearch {t} caret flips in 8 s: {flips}");
                SrCaretShow(true); await Still(t + "empty");
                _srBox!.Text = "a"; _srBox.Select(1, 0); await Task.Delay(700); SrCaretShow(true);
                Log.Info($"recsearch {t} a -> {s?.Results.Count}"); await Still(t + "a");
                Move(Engine.Direction.Left); await Task.Delay(100); Log.Info($"recsearch {t} left: caret {_srBox.SelectionStart}");
                Move(Engine.Direction.Down); await Task.Delay(600);
                Log.Info($"recsearch {t} down: typing {_srState != null} sel {s?.Sel}"); await Still(t + "list");
                Move(Engine.Direction.Up); await Task.Delay(300); Activate(); await Task.Delay(700);
                Log.Info($"recsearch {t} A on field: typing {_srState != null}, text '{_srBox.Text}' caret {_srBox.SelectionStart}");
                _srBox.Text = "没有这个游戏的名字"; _srBox.Select(9, 0); await Task.Delay(700); SrCaretShow(true); await Still(t + "none");
                _srBox.Text = new string('长', 60); _srBox.Select(60, 0); await Task.Delay(500); SrCaretShow(true); await Still(t + "long");
                Back(); await Task.Delay(500); Log.Info($"recsearch {t} B1: typing {_srState != null} open {_rs != null}");
                Back(); await Task.Delay(800); Log.Info($"recsearch {t} B2: open {_rs != null}");
            }
        }
        catch (Exception ex) { Log.Error("recsearch", ex); }
        Log.Info("recsearch done");
    }

    /// <summary>自测（--state=recsearchwords）：把 rec/search-words.txt 里的词逐个放进搜索框，记下结果；行尾带 ! 的截一张图。</summary>
    internal async Task RecSearchWordsAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        try
        {
            if (_cs?.Page is not { } p) throw new InvalidOperationException("no page");
            await SearchIndexRefresh();
            SrOpen(p); await Task.Delay(1200);
            foreach (var line in File.ReadAllLines(Path.Combine(dir, "search-words.txt")).Where(l => l.Trim().Length > 0))
            {
                string w = line.TrimEnd('!');
                var sw = System.Diagnostics.Stopwatch.StartNew();
                _srBox!.Text = w; _srBox.Select(w.Length, 0); await Task.Delay(300);
                sw.Restart(); SearchItems(w); double ms = sw.Elapsed.TotalMilliseconds;
                Log.Info($"recsearchwords [{w}] {_srState?.Results.Count} in {ms:0.0} ms: {string.Join(" | ", _srState!.Results.Take(3).Select(g => g.Title))}");
                if (!line.EndsWith('!')) continue;
                await Task.Delay(500); SrCaretShow(true);
                var r = new FrameRecorder { Full = true };
                if (r.Start(HostWindow)) { await Task.Delay(120); await r.StopAndSaveAsync(Path.Combine(dir, "words-" + w), System.Diagnostics.Stopwatch.GetTimestamp()); }
            }
        }
        catch (Exception ex) { Log.Error("recsearchwords", ex); }
        Log.Info("recsearchwords done");
    }

    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, nint extra);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint type);

    /// <summary>自测（--state=recsearchime）：真按键走一遍输入法（只在本窗口在前台、焦点在搜索框里时才发键），再试触屏点按。</summary>
    internal async Task RecSearchImeAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        async Task Keys(params byte[] vks)
        {
            foreach (byte vk in vks)
            {
                if (GetForegroundWindow() != _windowHandle || _srBox is not { } b || b.FocusState == FocusState.Unfocused) throw new InvalidOperationException("search box not in front");
                byte sc = (byte)MapVirtualKeyW(vk, 0); uint ext = vk is >= 0x21 and <= 0x28 ? 1u : 0;
                keybd_event(vk, sc, ext, 0); await Task.Delay(30); keybd_event(vk, sc, ext | 2, 0); await Task.Delay(70);
            }
        }
        async Task Still(string name)
        {
            var r = new FrameRecorder { Full = true, Display = true };
            if (!r.Start(HostWindow)) return;
            await Task.Delay(150);
            await r.StopAndSaveAsync(Path.Combine(dir, "ime-" + name), System.Diagnostics.Stopwatch.GetTimestamp());
        }
        try
        {
            if (_cs?.Page is not { } p) throw new InvalidOperationException("no page");
            SrOpen(p); await Task.Delay(2200);
            var s = _srState!;
            void Say(string tag) => Log.Info($"recsearchime {tag}: text '{_srBox!.Text}' composing {_srComposing} query '{s.Query}' results {s.Results.Count} sel {s.Sel} typing {SrTyping(s)} caret {_srCaretOn} open {_rs != null}");
            Say("open"); await Still("open");
            await Keys(0x47, 0x55, 0x41, 0x49); await Task.Delay(500); Say("guai"); await Still("guai");
            await Keys(0x20); await Task.Delay(700); Say("space"); await Still("space");
            await Keys(0x0D); await Task.Delay(700); Say("enter"); await Still("enter");
            var o = _cs.Root.Offset; float k = _cs.K;
            void Tap(float x, float y) => CsClick(o.X + x * k, o.Y + y * k);
            Tap(CaX + 60, CaTop + 50); await Task.Delay(500); Say("tap field");
            Tap(CaX + 400, 1000); await Task.Delay(500); Say("tap away");
            Tap(CaX + 60, CaTop + 50); await Task.Delay(500); Say("tap field again");
            Tap(170, 140); await Task.Delay(700); Log.Info($"recsearchime tap back 1: typing {SrTyping(s)} open {_rs != null}");
            if (_rs != null) { Tap(170, 140); await Task.Delay(700); Log.Info($"recsearchime tap back 2: open {_rs != null}"); }
        }
        catch (Exception ex) { Log.Error("recsearchime", ex); }
        Log.Info("recsearchime done");
    }
}
