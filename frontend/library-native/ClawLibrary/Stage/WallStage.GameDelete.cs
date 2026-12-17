// 删除游戏（12-17 jinyu：删了「终末地」提示已删除，卡片却还在首页和游戏库里，也没有删除动画；不要「再按一次」）。
//   确认：和「退出游戏」同一种小窗——标题「是否删除？」、封面、一行灰字说会怎样，白色「Ⓑ 否」+ 红色「Ⓐ 是」；点按钮、点窗外也行。
//   删除：卡片当场从这一页拿掉，不等后台、不重建页面（不闪）：
//     被删的卡往下沉 60、缩到 0.9、淡出（和卡片进场的「从下往上浮出来」正好反过来）；
//     后面的卡用和左右移动同一套临界阻尼弹簧滑进空位，焦点框留在原位、落到补上来的那张；途中再按方向键照常可打断。
//     从游戏菜单删：菜单的大封面原地照样沉下去淡出，不再飞回卡片。
//   后台：本地游戏 / 非 Steam 快捷方式 = 删记录 + 删 Steam 里的快捷方式（后台 local_games_remove）；Steam 游戏 = 在 Steam 里隐藏。
//     Steam 的文件晚一点才写盘，所以这次运行里删掉的编号先记着不上墙（Library.MarkRemoved）；后台失败就放回来并提示。
using System.Numerics;
using System.Text.Json.Nodes;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.UI.Composition;
using Windows.UI;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    // 离场：往下 60（进场是从下面 60 浮上来）、缩到 0.9、220 ms 淡出；位移 / 缩放是弹簧（刚度和焦点移动同级）
    private const float CsVanishDrop = 60, CsVanishScale = 0.9f, CsVanishK = 700;
    private const double CsVanishMs = 220;

    /// <summary>这一款能不能从游戏库删：Steam（隐藏）、本地游戏、Steam 里的非 Steam 快捷方式；Xbox 和文件夹里扫到的不行。</summary>
    private static bool GameDeletable(LibraryItem g) => g.Platform is "steam" or "local" or "other" && g.Id.All(char.IsAsciiDigit);

    private static string RqDeleteNote(LibraryItem g) => g.Platform == "steam" ? "只在 Steam 里隐藏，不卸载" : "不会删除游戏文件";

    // ---------------- 确认小窗 ----------------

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
        GameDelete(g);
    }

    /// <summary>点按小窗：按钮照手柄键；窗外 = 否 / 取消。</summary>
    private void RqClick(float x, float y)
    {
        if (_rq is not { } rq) return;
        float h = rq.H, x0 = (CsW - RqW) / 2, y0 = (CsH - h) / 2;
        if (x < x0 || x > x0 + RqW || y < y0 || y > y0 + h) { RqBack(); return; }
        float by = y0 + h - 40 - RqBtnH;
        if (y < by || y > by + RqBtnH) return;
        bool left = x < x0 + RqW / 2;
        if (rq.Remove != null) { if (left) RqBack(); else RqActivate(); return; }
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

    private void GameDelete(LibraryItem g)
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
        _ = GameDeleteBackend(g);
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
    private async Task GameDeleteBackend(LibraryItem g)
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
        }
        catch (Exception ex)
        {
            Log.Warn($"delete {g.Id}: {ex.Message}");
            Library.Unremove(g.Id);
            ApplyLibrarySnapshot(_lib.Refilter(), preservePosition: true);
            Toast(ex.Message.Contains("不支持的后台调用") ? "工具箱后台版本太旧" : $"没有删除：{ex.Message}");
        }
    }
}
