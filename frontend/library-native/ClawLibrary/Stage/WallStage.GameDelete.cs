// 删除游戏（12-17 jinyu：删了「终末地」提示已删除，卡片却还在首页和游戏库里，也没有删除动画；不要「再按一次」）。
// 两种删除（12-17 jinyu 第二条）：
//   平台上买的（Steam）= 卸载游戏文件：用 Steam 自己的卸载接口（不弹 Steam 窗口），卡片留在库里变「未安装」；没装的不给删。
//   本地添加的 = 从库里拿掉；小窗里一个勾选「同时删除游戏文件」（默认不勾，X / 点按切换），勾上删游戏文件夹（进回收站，
//   太大进不了回收站时 Windows 会问一句）。磁盘根、桌面、Program Files、Steam 库、扫描文件夹、里面还有别的游戏的文件夹都不给删。
//   确认：和「退出游戏」同一种小窗——标题「是否删除？」、封面、一行灰字说会怎样，白色「Ⓑ 否」+ 红色「Ⓐ 是」；点按钮、点窗外也行。
//   删除：卡片当场从这一页拿掉，不等后台、不重建页面（不闪）：
//     被删的卡往下沉 60、缩到 0.9、淡出（和卡片进场的「从下往上浮出来」正好反过来）；
//     后面的卡用和左右移动同一套临界阻尼弹簧滑进空位，焦点框留在原位、落到补上来的那张；途中再按方向键照常可打断。
//     从游戏菜单删：菜单的大封面原地照样沉下去淡出，不再飞回卡片。
//   后台：本地游戏 / 非 Steam 快捷方式 = 删记录 + 删 Steam 里的快捷方式（后台 local_games_remove）；Steam 游戏 = 在 Steam 里隐藏。
//     Steam 的文件晚一点才写盘，所以这次运行里删掉的编号先记着不上墙（Library.MarkRemoved）；后台失败就放回来并提示。
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    // 离场：往下 60（进场是从下面 60 浮上来）、缩到 0.9、220 ms 淡出；位移 / 缩放是弹簧（刚度和焦点移动同级）
    private const float CsVanishDrop = 60, CsVanishScale = 0.9f, CsVanishK = 700;
    private const double CsVanishMs = 220;

    /// <summary>这一款能不能删：装好的 Steam 游戏（卸载）、本地游戏、Steam 里的非 Steam 快捷方式；Xbox 和文件夹里扫到的不行。</summary>
    private static bool GameDeletable(LibraryItem g) => (g.Platform is "local" or "other" || g.Platform == "steam" && g.Installed) && g.Id.All(char.IsAsciiDigit);

    private const float RqFilesH = 124;

    private static string RqDeleteNote(RqState rq) => rq.Remove!.Platform == "steam"
        ? (rq.Bytes > 0 ? $"删除游戏文件，释放 {DlSize(rq.Bytes)}" : "删除游戏文件")
        : RqHasFiles(rq) ? "从游戏库移除" : "从游戏库移除，不删除游戏文件";

    private static bool RqHasFiles(RqState rq) => rq.Remove is { Platform: not "steam" } && (rq.FilesDir != null || rq.FilesBlocked != null);

    /// <summary>勾选行：☐ 同时删除游戏文件 Ⓧ；下面一行灰字是要删的文件夹（勾上才显示），不能删时写原因。</summary>
    private void RqPaintFiles(CanvasDrawingSession ds, RqState rq)
    {
        // 12-17 jinyu：不要勾选框（库里没有这种控件），也不显示路径。改成设置页那种一行：左边文字，右边液态玻璃开关；↑ 移到这一行按 A 切换，或者点按（jinyu：只要确认 / 取消，不加快捷键）。
        float x = 40, w = RqW - 80, h = 92, y = rq.TextBottom + 44 + 20, cy = y + h / 2;
        bool off = rq.FilesBlocked != null;
        DkWell(ds, x, y, w, h, h / 2);
        string label = "同时删除游戏文件";
        using (var tf = new CanvasTextFormat { FontFamily = RmFont(label), FontSize = 34, FontWeight = RsWt(label), VerticalAlignment = CanvasVerticalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap })
            ds.DrawText(label, new Windows.Foundation.Rect(x + 40, y, 420, h), off ? RsSub : RmInk, tf);
        float right = x + w - 40;
        if (off)
        {
            using var sf = new CanvasTextFormat { FontFamily = RmFont(rq.FilesBlocked!), FontSize = 26, FontWeight = RsWt(rq.FilesBlocked!, 500), HorizontalAlignment = CanvasHorizontalAlignment.Right, VerticalAlignment = CanvasVerticalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap };
            ds.DrawText(rq.FilesBlocked!, new Windows.Foundation.Rect(x + 380, y, right - x - 380, h), RsSub, sf);
            return;
        }
        float tw = 112, th = ApTgGeo(tw).H, tx = x + w - (h - th) / 2 - tw;   // 开关离右边 = 离上下边，套在胶囊里
        ApToggle(ds, tx, cy, tw, rq.Files, "rq-files");
    }

    /// <summary>删除小窗里的方向键：↑ 到「同时删除游戏文件」这一行，↓ 回到是 / 否。别的小窗不动。</summary>
    private void RqMove(Direction dir)
    {
        if (_rq is not { Remove: not null, Busy: false, Closing: false } rq || !RqHasFiles(rq) || rq.FilesBlocked != null
            || dir is Direction.Left or Direction.Right || (dir == Direction.Up) == rq.OnFiles) { Cue(Sfx.Bump); return; }
        rq.OnFiles = dir == Direction.Up;
        Cue(Sfx.Nav);
        RqFilesCursor(rq);
    }

    /// <summary>这一行的焦点框：和菜单行一样的括号 + 光晕，跟着 OnFiles 淡入淡出。</summary>
    private void RqFilesCursor(RqState rq)
    {
        float x = 40, w = RqW - 80, h = 92, y = rq.TextBottom + 44 + 20, pad = 44;
        float o = CurOutsetFor(w, h), W = w + o * 2, H = h + o * 2, r = h / 2 + o;
        if (rq.FilesCur == null)
        {
            float R = CsRaster, sw = W + pad * 2, sh = H + pad * 2;
            var surf = G.Surface((int)MathF.Ceiling(sw * R), (int)MathF.Ceiling(sh * R));
            using (var path = CocoonBracketPath(G.Device, W, H, r, pad))
            using (var ds = CanvasComposition.CreateDrawingSession(surf))
            {
                ds.Clear(Colors.Transparent);
                using var cl = new CanvasCommandList(ds);
                using (var s = cl.CreateDrawingSession()) { s.Transform = Matrix3x2.CreateScale(R); s.DrawGeometry(path, CurGlowColor, RwSw * 2, RwRoundStroke); }
                using (var blur = new Microsoft.Graphics.Canvas.Effects.GaussianBlurEffect { Source = cl, BlurAmount = CurGlowBlurDp * RwDp * R / 2, BorderMode = Microsoft.Graphics.Canvas.Effects.EffectBorderMode.Soft })
                    ds.DrawImage(blur);
                ds.Transform = Matrix3x2.CreateScale(R);
                ds.DrawGeometry(path, Colors.White, RwSw, RwRoundStroke);
            }
            rq.FilesCur = G.Sprite(G.C.CreateSurfaceBrush(surf), relative: false);
            rq.FilesCur.Size = new Vector2(sw, sh);
            rq.FilesCur.Offset = new Vector3(RqPad + x - o - pad, RqPad + y - o - pad, 0);
            rq.FilesCur.Opacity = 0;
            rq.Card.Children.InsertAtTop(rq.FilesCur);
        }
        float to = rq.OnFiles ? 1 : 0;
        if (Reduced) rq.FilesCur.Opacity = to;
        else rq.FilesCur.StartAnimation("Opacity", CsS(to, 120, Bezier.EaseOut));
    }

    /// <summary>A（焦点在这一行）/ 点这一行：开 / 关「同时删除游戏文件」。</summary>
    private void RqToggleFiles()
    {
        if (_rq is not { Remove: not null } rq || !RqHasFiles(rq)) { Cue(Sfx.Bump); return; }
        if (rq.FilesBlocked != null) { Cue(Sfx.Bump); return; }
        rq.Files = !rq.Files;
        Cue(rq.Files ? Sfx.ToggleOn : Sfx.ToggleOff);
        RqPaint(rq);
    }

    // ---------------- 确认小窗 ----------------

    /// <summary>
    /// 12-17 通用「是 / 否」小窗（和删除确认同一个：标题、封面、一行灰字、白色「Ⓑ 否」+「Ⓐ 是」，点按钮 / 点窗外也行）。
    /// 二级页（游戏配置）开着时挂在它上面；按「是」先收掉小窗再做 yes。
    /// </summary>
    private void RqAsk(LibraryItem g, string title, string? note, Action yes, bool red = false)
    {
        if (_cs?.Page is not { } p || _rq != null) { Cue(Sfx.Bump); return; }
        Cue(Sfx.ModalShow);
        var root = G.Container(relative: false);
        root.Size = new Vector2(CsW, CsH);
        var scrim = G.Sprite(G.Solid(RmScrim), relative: false);
        scrim.Size = new Vector2(CsW, CsH);
        SpriteVisual Sp() => G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        var rq = new RqState { Root = root, Scrim = scrim, Card = Sp(), Icon = Sp(), Page = p, Ask = title, AskNote = note, AskItem = g, AskYes = yes, AskRed = red };
        _rq = rq;
        root.Children.InsertAtTop(scrim);
        root.Children.InsertAtTop(rq.Card);
        root.Children.InsertAtTop(rq.Icon);
        _cs.Root.Children.InsertAtTop(root);
        if (_rm == null && _rs == null) RwBackdropFx(p, true, Reduced ? 1 : 230);
        (rq.H, rq.TextBottom) = RqMeasure(rq);
        float h = rq.H, x0 = (CsW - RqW) / 2, y0 = (CsH - h) / 2;
        RqPlaceIcon(rq.Icon, ref rq.IconSurf, g, x0 + RqW / 2 - RqCoverW / 2, y0 + RqCoverY);
        RqPaint(rq);
        if (Reduced) return;
        scrim.Opacity = 0;
        scrim.StartAnimation("Opacity", CsS(1, 230, Bezier.EaseOut));
        rq.Card.Opacity = 0;
        rq.Card.Scale = new Vector3(0.94f, 0.94f, 1);
        rq.Card.StartAnimation("Opacity", CsS(1, 80, Bezier.EaseOut));
        rq.Card.StartAnimation("Scale", CsV3(Vector3.One, 160, new Bezier(0.22f, 1f, 0.36f, 1f)));
        rq.Icon.Opacity = 0;
        rq.Icon.StartAnimation("Opacity", CsS(1, 150, Bezier.EaseOut, 50));
    }

    /// <summary>弹「是否删除？」。overCc = 从控制中心（设置页）里开的：挂到最上层，不糊首页。</summary>
    private void RqShowDelete(LibraryItem g, bool overCc, Action? done = null)
    {
        if (_cs?.Page is not { } p || _rq != null) { Cue(Sfx.Bump); return; }
        if (!GameDeletable(g)) { Cue(Sfx.Bump); Toast("这款不能从这里删除"); return; }
        Cue(Sfx.ModalShow);
        var root = G.Container(relative: false);
        root.Size = new Vector2(CsW, CsH);
        var scrim = G.Sprite(G.Solid(RmScrim), relative: false);
        scrim.Size = new Vector2(CsW, CsH);
        SpriteVisual Sp() => G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        var rq = new RqState { Root = root, Scrim = scrim, Card = Sp(), Icon = Sp(), Page = p, Remove = g, OverCc = overCc, Done = done };
        if (g.Platform == "steam") rq.Bytes = _steamRoot is { } sr ? Steam.InstallSize(sr, g.Id) : 0;
        else (rq.FilesDir, rq.FilesBlocked) = GameFilesDir(g);
        _rq = rq;
        root.Children.InsertAtTop(scrim);
        root.Children.InsertAtTop(rq.Card);
        root.Children.InsertAtTop(rq.Icon);
        if (overCc)
        {
            // 和全局提示同一个摆法：设计坐标 1920×1200 按屏幕缩放、居中
            float k = CsK;
            root.Scale = new Vector3(k, k, 1);
            root.Offset = new Vector3((float)(View.Width - CsW * k) / 2, (float)(View.Height - CsH * k) / 2, 0);
            _top.Children.InsertAtTop(root);
        }
        else
        {
            _cs.Root.Children.InsertAtTop(root);
            if (_rm == null) RwBackdropFx(p, true, Reduced ? 1 : 230);
        }
        (rq.H, rq.TextBottom) = RqMeasure(rq);
        float h = rq.H, x0 = (CsW - RqW) / 2, y0 = (CsH - h) / 2;
        RqPlaceIcon(rq.Icon, ref rq.IconSurf, g, x0 + RqW / 2 - RqCoverW / 2, y0 + RqCoverY);
        RqPaint(rq);
        if (Reduced) return;
        scrim.Opacity = 0;
        scrim.StartAnimation("Opacity", CsS(1, 230, Bezier.EaseOut));
        rq.Card.Opacity = 0;
        rq.Card.Scale = new Vector3(0.94f, 0.94f, 1);
        rq.Card.StartAnimation("Opacity", CsS(1, 80, Bezier.EaseOut));
        rq.Card.StartAnimation("Scale", CsV3(Vector3.One, 160, new Bezier(0.22f, 1f, 0.36f, 1f)));
        rq.Icon.Opacity = 0;
        rq.Icon.StartAnimation("Opacity", CsS(1, 150, Bezier.EaseOut, 50));
    }

    /// <summary>「是」：小窗一帧收掉，开始删。</summary>
    private void RqDeleteYes(RqState rq)
    {
        if (rq.Remove is not { } g) return;
        Cue(Sfx.Activate);
        RqClose(instant: true);
        rq.Done?.Invoke();
        if (g.Platform == "steam") _ = GameUninstallSteam(g, rq.Bytes);
        else GameDelete(g, rq.Files && rq.FilesBlocked == null ? rq.FilesDir : null);
    }

    /// <summary>点按小窗：按钮照手柄键；窗外 = 否 / 取消。</summary>
    private void RqClick(float x, float y)
    {
        if (_rq is not { } rq) return;
        float h = rq.H, x0 = (CsW - RqW) / 2, y0 = (CsH - h) / 2;
        if (x < x0 || x > x0 + RqW || y < y0 || y > y0 + h) { RqBack(); return; }
        if (RqHasFiles(rq) && y >= y0 + rq.TextBottom + 44 && y < y0 + rq.TextBottom + 44 + RqFilesH) { RqToggleFiles(); return; }
        float by = y0 + h - 40 - RqBtnH;
        if (y < by || y > by + RqBtnH) return;
        bool left = x < x0 + RqW / 2;
        if (rq.Remove != null || rq.Ask != null) { if (left) RqBack(); else RqActivate(); return; }
        if (rq.Next != null && left) { RqY(); return; }
        RqActivate();
    }

    /// <summary>控制中心开着时（设置页里开的删除确认）：输入先给小窗。</summary>
    private bool RqOverCcInput(string what)
    {
        if (_rq is not { OverCc: true }) return false;
        switch (what)
        {
            case "a": RqActivate(); break;
            case "b": RqBack(); break;
            default: Cue(Sfx.Bump); break;
        }
        return true;
    }

    private bool RqOverCcClick(double sx, double sy)
    {
        if (_rq is not { OverCc: true } rq) return false;
        var o = rq.Root.Offset;
        float k = rq.Root.Scale.X;
        RqClick((float)((sx - o.X) / k), (float)((sy - o.Y) / k));
        return true;
    }

    // ---------------- 删除 ----------------

    private void GameDelete(LibraryItem g, string? filesDir = null)
    {
        Library.MarkRemoved(g.Id);
        var next = _lib.Refilter();
        bool menu = _rm is { Closing: false } rm && rm.Item.Id == g.Id;
        if (menu) RmClose(deleted: true);
        bool inPlace = false;
        if (_cs?.Page is { } p && p.Items.Any(x => x.Id == g.Id))
        {
            var tabsWas = RwTabsShown();
            _lib = next;
            _allTabs = null;
            ApplyTabPrefs();
            if (_ccGameId == g.Id) _ccGameId = null;
            inPlace = CsRemoveInPlace(p, g.Id);
            // 删掉的是「本地」页签的最后一款：页签没了，等卡片走完再按新的页签重排
            if (inPlace && !RwTabsShown().SequenceEqual(tabsWas)) After(CsVanishMs + 200, CsRebuild);
        }
        if (!inPlace) ApplyLibrarySnapshot(next, preservePosition: true);
        _ = GameDeleteBackend(g, filesDir);
    }

    /// <summary>
    /// 卡片原地拿掉：被删的那张单独离场，后面的卡改编号、弹簧滑进空位（首页最多 N 款时从后面补一张进来）。
    /// 新列表和「原列表去掉这一款」对不上（排序 / 筛选变了）就返回 false，由调用方整页重建。
    /// </summary>
    private bool CsRemoveInPlace(CsPage p, string id)
    {
        int r = p.Items.FindIndex(x => x.Id == id);
        if (r < 0) return false;
        var fresh = CsList(p.Tab);
        var expect = p.Items.Where(x => x.Id != id).Select(x => x.Id).ToList();
        if (fresh.Count < expect.Count || !expect.SequenceEqual(fresh.Take(expect.Count).Select(x => x.Id))) return false;
        if (p.Cases.Remove(r, out var dead)) CsVanish(p, dead);
        foreach (var i in p.Cases.Keys.Where(i => i > r).OrderBy(i => i).ToList())
        {
            var c = p.Cases[i];
            p.Cases.Remove(i);
            c.Index = i - 1;
            p.Cases[i - 1] = c;
        }
        p.Items = fresh;
        int n = fresh.Count;
        if (p.Sel > r) p.Sel--;   // 焦点在后面的卡上：还是那一款
        p.Prev = p.Sel;           // 删的就是焦点卡：补上来的那张接过焦点，框不动、不套圈
        p.Sel = Math.Clamp(p.Sel, 0, Math.Max(0, n - 1));   // 删的是最后一张：焦点退到前一张（框滑过去）
        p.Ai = p.Sel; p.InRecent = false;
        if (p.Rw is { XFocus: true }) RwXFocus(p, false, quiet: true);
        if (p.Tab == 0) CsLayoutRow(p, animate: true); else RwLayoutGrid(p, animate: true);
        if (n == 0) RwCursorShow(p, false);
        CsNoteSpot();
        Log.Info($"delete {id}: removed in place at {r} of {n + 1} (tab {p.Tab})");
        return true;
    }

    /// <summary>被删的卡离场：往下沉、缩小、淡出，走完再拆。</summary>
    private void CsVanish(CsPage p, CsCase dead)
    {
        var root = dead.Root;
        void Drop()
        {
            try { p.Row?.Children.Remove(root); } catch (ObjectDisposedException) { }
            try { CsDisposeCase(dead); } catch (ObjectDisposedException) { }
        }
        if (Reduced) { Drop(); return; }
        try
        {
            float k = root.Scale.X * CsVanishScale;
            root.StartAnimation("Offset", RwSpring(dead.Offset + new Vector3(0, CsVanishDrop, 0), CsVanishK));
            root.StartAnimation("Scale", RwSpring(new Vector3(k, k, 1), CsVanishK));
            root.StartAnimation("Opacity", CsS(0, CsVanishMs, CsQuart));
        }
        catch (ObjectDisposedException) { return; }
        After(CsVanishMs + 60, Drop);
    }

    /// <summary>后台：本地 / 快捷方式删记录和 Steam 快捷方式，Steam 游戏在 Steam 里隐藏。失败就把卡放回来。</summary>
    private async Task GameDeleteBackend(LibraryItem g, string? filesDir)
    {
        try
        {
            _agent ??= new AgentClient();
            if (g.Platform == "steam")
            {
                var req = new JsonObject { ["id"] = g.Id, ["platform"] = g.Platform, ["title"] = g.Title };
                await _agent.CallLong("game_settings_set", 40, req, JsonValue.Create("hidden"), JsonValue.Create(true));
                Toast($"已在 Steam 中隐藏「{g.Title}」");
            }
            else
            {
                await _agent.Call("local_games_remove", JsonValue.Create(g.Id));
                // 只记下后台的新状态，不重建页面（卡片已经原地拿掉了）；设置页的本地游戏列表跟着更新
                if (await _agent.Call("local_games_state") is JsonObject o)
                {
                    _lgState = (JsonObject)o.DeepClone();
                    _localLibraryStamp = LgStamp();
                }
                if (_stOpen && !_agOpen && _stCat == 1 && _stBrowse == null) Repaint();
            }
            Log.Info($"delete {g.Id} ({g.Platform}) done");
            if (filesDir != null)
            {
                var (ok, err) = await Task.Run(() => RecycleFolder(filesDir));
                Log.Info($"delete {g.Id} files {filesDir}: {(ok ? "recycled" : err)}");
                Toast(ok ? $"游戏文件已移到回收站" : $"游戏已移除，文件没删掉：{err}");
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"delete {g.Id}: {ex.Message}");
            Library.Unremove(g.Id);
            ApplyLibrarySnapshot(_lib.Refilter(), preservePosition: true);
            Toast(ex.Message.Contains("不支持的后台调用") ? "工具箱后台版本太旧" : $"没有删除：{ex.Message}");
        }
    }

    // ---------------- Steam：卸载 ----------------

    /// <summary>Steam 游戏：Steam 自己的卸载（不弹窗），卡片留着变「未安装」；只看已安装时卡片原地拿掉。</summary>
    private async Task GameUninstallSteam(LibraryItem g, long bytes)
    {
        if (_rm is { Closing: false } rm && rm.Item.Id == g.Id) RmClose();
        if (!uint.TryParse(g.Id, out var appid)) return;
        if (!_uninstalling.Add(g.Id)) { Toast($"「{g.Title}」正在卸载"); return; }
        Toast($"正在卸载「{g.Title}」");
        Log.Info($"delete {g.Id}: steam uninstall ({bytes} bytes)");
        (bool ok, string? err) r;
        try { r = await SteamDownloads.Uninstall(appid, g.Title, bytes); }
        finally { _uninstalling.Remove(g.Id); }
        // 12-17：等 Steam 真卸掉了再改卡片；没卸掉就不动，告诉用户
        if (!r.ok) { Cue(Sfx.Error); Toast($"没能卸载「{g.Title}」：{r.err}"); return; }
        var installed = _steamRoot is { } sr ? Steam.ReadInstalled(sr) : _lib.Games.Where(x => x.Platform == "steam" && x.Installed).Select(x => x.Id).ToHashSet();
        installed.Remove(g.Id);   // appmanifest 可能还没删干净；Steam 已经说没装了
        _lib = _lib.Refilter(installed);
        _allTabs = null;
        ApplyTabPrefs();
        if (_cs?.Page is { } p) CsRefreshInPlace(p, g.Id);
        Toast($"已卸载「{g.Title}」");
    }

    private readonly HashSet<string> _uninstalling = new();

    /// <summary>库没变顺序时原地刷新标记（正在玩 / 未安装胶囊）；只是少了这一款就原地拿掉；别的情况整页重建。</summary>
    private void CsRefreshInPlace(CsPage p, string id)
    {
        var fresh = CsList(p.Tab);
        if (fresh.Select(x => x.Id).SequenceEqual(p.Items.Select(x => x.Id)))
        {
            p.Items = fresh;
            RwMarkRunning(p);
            return;
        }
        if (!CsRemoveInPlace(p, id)) CsRebuild();
    }

    // ---------------- 本地：游戏文件 ----------------

    private static readonly HashSet<string> GfBinNames = new(StringComparer.OrdinalIgnoreCase) { "bin", "bin32", "bin64", "binaries", "win32", "win64", "x86", "x64" };

    /// <summary>
    /// 要删的游戏文件夹：程序所在的文件夹；程序在 bin / Binaries\Win64 这类子目录里就往上找。
    /// 不能删的（返回原因）：磁盘根、系统 / 用户文件夹、Steam 库、设置里的扫描文件夹（或它们的上级），里面还有别的游戏，游戏正在运行。
    /// </summary>
    private (string? Dir, string? Blocked) GameFilesDir(LibraryItem g)
    {
        try
        {
            string? exe = g.LocalExePath ?? g.ExePath;
            if (exe == null && g.Platform == "other")
                exe = Steam.ShortcutTargets(_steamUser).FirstOrDefault(s => s.AppId == g.Id).Exe;
            exe = exe?.Trim().Trim('"');
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return (null, null);
            string dir = Path.GetFullPath(Path.GetDirectoryName(exe)!).TrimEnd('\\');
            for (int i = 0; i < 3 && GfBinNames.Contains(Path.GetFileName(dir)) && Path.GetDirectoryName(dir) is { } up && up.Length > 3; i++) dir = up.TrimEnd('\\');
            if (RunningGame(g.Id) != null) return (dir, "游戏正在运行，不能删文件");
            static string N(string s) => Path.GetFullPath(s).TrimEnd('\\') + "\\";
            string d = N(dir);
            if (Path.GetPathRoot(dir) is { } r && N(r) == d || dir.Count(c => c == '\\') < 1) return (dir, "不能删整个磁盘");
            var guarded = new List<string>();
            foreach (var sf in new[] { Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.UserProfile,
                Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.Windows,
                Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.CommonApplicationData,
                Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyMusic })
                if (Environment.GetFolderPath(sf) is { Length: > 0 } f) guarded.Add(f);
            guarded.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
            guarded.AddRange(_prefs.Folders);
            if (_steamRoot is { } sr)
            {
                guarded.Add(sr);
                foreach (var lib in Steam.InstallDirs(sr).Values) { if (Path.GetDirectoryName(Path.GetDirectoryName(lib)) is { } sa) guarded.Add(sa); }
            }
            foreach (var gd in guarded)
            {
                string n = N(gd);
                if (n.StartsWith(d, StringComparison.OrdinalIgnoreCase)) return (dir, "这个文件夹不能删");   // 就是它，或它的上级
            }
            if (d.StartsWith(N(Environment.GetFolderPath(Environment.SpecialFolder.Windows)), StringComparison.OrdinalIgnoreCase)) return (dir, "这个文件夹不能删");
            // 里面还有别的游戏（同一个文件夹装了好几款、或者选到了游戏合集的上级）
            foreach (var o in _lib.Games)
            {
                if (o.Id == g.Id) continue;
                string? oe = o.LocalExePath ?? o.ExePath;
                if (oe != null && N(Path.GetDirectoryName(oe.Trim().Trim('"')) ?? "").StartsWith(d, StringComparison.OrdinalIgnoreCase)) return (dir, "文件夹里还有别的游戏，不能删");
            }
            if (_steamRoot is { } sr2 && Steam.InstallDirs(sr2).Values.Any(x => N(x).StartsWith(d, StringComparison.OrdinalIgnoreCase))) return (dir, "文件夹里还有 Steam 游戏，不能删");
            return (dir, null);
        }
        catch (Exception ex) { Log.Warn($"files dir {g.Id}: {ex.Message}"); return (null, null); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ShFileOp
    {
        public nint Hwnd; public uint Func; public nint From, To; public ushort Flags; public int Aborted; public nint Mappings, Title;
    }

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW")]
    private static extern int SHFileOperation(ref ShFileOp op);

    /// <summary>整个文件夹移到回收站（进不了回收站时 Windows 自己问要不要直接删）。</summary>
    private (bool Ok, string? Error) RecycleFolder(string dir)
    {
        if (!Directory.Exists(dir)) return (false, "文件夹不在了");
        nint from = Marshal.StringToHGlobalUni(dir + "\0");
        try
        {
            // FO_DELETE；FOF_SILENT | FOF_NOCONFIRMATION | FOF_ALLOWUNDO | FOF_NOERRORUI | FOF_WANTNUKEWARNING
            var op = new ShFileOp { Hwnd = _windowHandle, Func = 3, From = from, Flags = 0x4 | 0x10 | 0x40 | 0x400 | 0x4000 };
            int rc = SHFileOperation(ref op);
            if (rc != 0) return (false, $"错误 {rc:X}");
            if (op.Aborted != 0) return (false, "取消了");
            return (!Directory.Exists(dir), Directory.Exists(dir) ? "有文件删不掉（可能正在使用）" : null);
        }
        finally { Marshal.FreeHGlobal(from); }
    }
}
