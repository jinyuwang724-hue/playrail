// 装没装的 Steam 游戏（12-16 设计稿「安装确认」）：按 A 不再跳 Steam 的安装窗口，开我们自己的一页——
//   左边完整竖封面；右边游戏名、要占多少空间，每个 Steam 库目录一张卡（盘符、路径、可用空间、装完还剩多少，不够的灰掉），
//   底下「安装」。按下后由 SteamDownloads.Install 接管 Steam 的安装流程，选的盘直接交给 Steam，不弹 Steam 的窗口。
//   要接受许可协议的游戏：同一页换成协议列表（「查看」在浏览器里打开协议原文），「接受并安装」后才继续。
//   要 CD Key 之类 Steam 才能处理的步骤：交回 Steam 自己的窗口。
using System.Numerics;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Windows.UI;
using Rect = Windows.Foundation.Rect;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private sealed class DiState
    {
        public required LibraryItem Game;
        public uint AppId;
        public long Size = -1;
        public List<SteamDownloads.Folder>? Folders;
        public int Folder = -1;          // 选中的库目录（Index）
        public int Sel;                  // 焦点：0..n-1 盘，n = 安装（协议页：0..m-1 协议，m = 接受）
        public int Phase;                // 0 选盘、1 正在交给 Steam、2 许可协议
        public List<SteamDownloads.Eula> Eulas = new();
        public List<(float X, float Y, float W, float H, float R, Action Act)> Targets = new();
    }

    private const float DiCoverX = 176, DiCoverW = 380, DiCoverH = 570, DiCoverY = 250, DiX = 640, DiW = 1104;

    /// <summary>从游戏卡按 A（没装的 Steam 游戏）进来。</summary>
    private void DiOpen(LibraryItem g)
    {
        if (!uint.TryParse(g.Id, out var appid) || _cs?.Page is not { } p) { DiFallback(g); return; }
        var s = new DiState { Game = g, AppId = appid };
        Cue(Sfx.ModalShow);
        var page = new RsPage
        {
            Title = "安装",
            NoY = true,
            Build = () => new(),
            Paint = ds => DiPaint(ds, s),
            Move = dir => DiMove(s, dir),
            Activate = () => DiActivate(s),
            Click = (x, y) => DiClick(s, x, y),
            FocusRect = () => DiFocus(s),
            Lock = () => s.Phase == 1,
            // 协议那一步按 B 退掉：取消 Steam 那边挂着的安装
            Closed = () => { if (s.Phase == 2) _ = SteamDownloads.CancelInstall(); },
        };
        if (_rs is { } rs && rs.Stack.Count > 0) RsPush(page);
        else RsOpen(g, p, page);
        _ = DiLoad(s);
    }

    private void DiFallback(LibraryItem g)
    {
        SystemInfo.Open($"steam://install/{g.Id}");
        Toast($"在 Steam 里安装「{g.Title}」");
    }

    private async Task DiLoad(DiState s)
    {
        // 12-17：盘先出来（Steam 很快就给），大小随后补上——以前等大小（Steam 没缓存时要等满 6 秒）才画右边，一直是空白
        var sizeTask = SteamDownloads.SizeOf(s.AppId);
        var foldersTask = SteamDownloads.Folders();
        // 本地 libraryfolders.vdf 先画（不等 Steam）；Steam 的回来后换掉（盘名、默认目录以 Steam 为准）
        var local = SteamDownloads.LocalFolders(_steamRoot);
        if (local.Count > 0 && !foldersTask.IsCompleted)
        {
            s.Folders = local;
            var fitL = local.Where(f => s.Size <= 0 || f.Free > s.Size).ToList();
            s.Folder = (fitL.FirstOrDefault() ?? local[0]).Index;
            s.Sel = fitL.Count > 0 ? local.Count : 0;
            RsPaintSoon();
        }
        var fromSteam = await foldersTask;
        if (fromSteam.Count > 0) s.Folders = fromSteam;
        else if (local.Count == 0) { RsCloseAll(); DiFallback(s.Game); return; }
        void Pick()
        {
            // 默认选 Steam 的默认库目录；放不下就选第一个放得下的
            var fit = s.Folders!.Where(f => s.Size <= 0 || f.Free > s.Size).ToList();
            s.Folder = (fit.FirstOrDefault(f => f.Default) ?? fit.FirstOrDefault() ?? s.Folders![0]).Index;
            s.Sel = fit.Count > 0 ? s.Folders!.Count : 0;   // 焦点直接在「安装」上
        }
        Pick();
        RsPaintSoon();
        int sel = s.Sel, folder = s.Folder;
        s.Size = await sizeTask;
        if (s.Phase == 0 && s.Sel == sel && s.Folder == folder) Pick();   // 用户还没动过才按大小重新挑盘
        RsPaintSoon();
    }

    private void DiPaint(CanvasDrawingSession ds, DiState s)
    {
        s.Targets.Clear();
        var g = s.Game;
        // 左：完整竖封面（原比例放进框里，不裁）
        string? art = g.Art is { } kit ? (kit.Has('p') ? kit.File('p') : kit.Has('q') ? kit.File('q') : null) : LaunchArtFiles(g).Portrait;
        if (AgBitmapOf(art) is { } cover)
        {
            double k = Math.Min(DiCoverW / cover.Size.Width, DiCoverH / cover.Size.Height);
            float iw = (float)(cover.Size.Width * k), ih = (float)(cover.Size.Height * k);
            float ix = DiCoverX + (DiCoverW - iw) / 2, iy = DiCoverY;
            RsSoftShadow(ds, ix + 6, iy + 14, iw - 12, ih, 24, 16, CocoonPalette.Dark ? 0.5f : 0.28f);
            using var rr = CanvasGeometry.CreateRoundedRectangle(ds.Device, ix, iy, iw, ih, 24, 24);
            using (ds.CreateLayer(1, rr)) ds.DrawImage(cover, new Rect(ix, iy, iw, ih), cover.Bounds, 1, CanvasImageInterpolation.HighQualityCubic);
        }
        else ds.FillRoundedRectangle(DiCoverX, DiCoverY, DiCoverW, DiCoverH, 24, 24, GfFill3);

        // 右：名字 + 大小
        CaText(ds, g.Title, DiX, 236, DiW, 70, 52, RmInk, wrap: false);
        string need = s.Size > 0 ? $"需要 {DlSize(s.Size)}" : s.Size == 0 ? "" : "…";
        CaText(ds, need, DiX, 314, DiW, 44, 30, RsSub, wrap: false);

        if (s.Phase == 2) { DiPaintEulas(ds, s); return; }
        if (s.Folders == null) return;

        // 每个库目录一张卡
        float y = 400, ch = 132;
        int n = s.Folders.Count;
        for (int i = 0; i < n; i++)
        {
            var f = s.Folders[i];
            bool fits = s.Size <= 0 || f.Free > s.Size;
            bool chosen = f.Index == s.Folder;
            float fy = y + i * (ch + 20);
            ScCard(ds, DiX, fy, DiW, ch);
            // 选中：右边一个主题色实心勾；没选：空心圈
            float rx = DiX + DiW - 70, ry = fy + ch / 2;
            if (chosen && fits)
            {
                using var br = new Microsoft.Graphics.Canvas.Brushes.CanvasLinearGradientBrush(ds.Device, RwC1, RwC2) { StartPoint = new Vector2(rx - 20, ry - 20), EndPoint = new Vector2(rx + 20, ry + 20) };
                ds.FillCircle(rx, ry, 20, br);
                using var pb = new CanvasPathBuilder(ds.Device);
                pb.BeginFigure(rx - 9, ry); pb.AddLine(rx - 2.5f, ry + 6.5f); pb.AddLine(rx + 9.5f, ry - 6); pb.EndFigure(CanvasFigureLoop.Open);
                using var tick = CanvasGeometry.CreatePath(pb);
                ds.DrawGeometry(tick, Color.FromArgb(255, 255, 255, 255), 4, RwRoundStroke);
            }
            else ds.DrawCircle(rx, ry, 19, fits ? GfLabel3 : GfFill3, 3);
            var ink = fits ? RmInk : GfLabel3;
            using (var fd = new CanvasTextFormat { FontFamily = RwPoppinsB, FontSize = 40, FontWeight = new Windows.UI.Text.FontWeight(700), WordWrapping = CanvasWordWrapping.NoWrap })
                ds.DrawText(f.Drive, new Rect(DiX + 40, fy + 22, 100, 56), ink, fd);
            CaText(ds, f.Path, DiX + 130, fy + 30, DiW - 300, 44, 28, fits ? RsSub : GfLabel3, wrap: false);
            string free = !fits ? $"可用 {DlSize(f.Free)} · 空间不足" : s.Size > 0 ? $"可用 {DlSize(f.Free)} · 装完剩 {DlSize(f.Free - s.Size)}" : $"可用 {DlSize(f.Free)}";
            CaText(ds, free, DiX + 40, fy + 80, DiW - 200, 40, 26, fits ? RsSub : Color.FromArgb(255, 0xF0, 0x8A, 0x24), wrap: false);
            int idx = f.Index;
            s.Targets.Add((DiX, fy, DiW, ch, 36, () =>
            {
                if (!fits) { Cue(Sfx.Bump); return; }
                s.Folder = idx;
                s.Sel = s.Folders.Count;   // 选好盘，焦点落到「安装」
            }));
        }
        // 安装
        float by = MathF.Max(y + n * (ch + 20) + 30, DiCoverY + DiCoverH - 84);   // 和封面底边对齐
        bool ok = s.Folders.Any(f => f.Index == s.Folder && (s.Size <= 0 || f.Free > s.Size));
        string label = s.Phase == 1 ? "正在开始…" : "安装";
        DiButton(ds, label, DiX + DiW - 300, by, 300, 84, ok && s.Phase == 0);
        s.Targets.Add((DiX + DiW - 300, by, 300, 84, 42, () =>
        {
            if (!ok || s.Phase != 0) { Cue(Sfx.Bump); return; }
            _ = DiStart(s);
        }));
    }

    private void DiPaintEulas(CanvasDrawingSession ds, DiState s)
    {
        float y = 400, ch = 112;
        CaText(ds, "许可协议", DiX, y - 10, DiW, 50, 34, RmInk, wrap: false);
        y += 60;
        for (int i = 0; i < s.Eulas.Count; i++)
        {
            var e = s.Eulas[i];
            float fy = y + i * (ch + 16);
            ScCard(ds, DiX, fy, DiW, ch);
            string name = s.Eulas.Count > 1 ? $"许可协议 {i + 1}" : "最终用户许可协议";
            CaText(ds, name, DiX + 40, fy + 32, DiW - 300, 50, 32, RmInk, wrap: false);
            DlPill(ds, "查看", DiX + DiW - 40 - 150, fy + (ch - 64) / 2, 150, 64, primary: false);
            string url = e.Url;
            s.Targets.Add((DiX, fy, DiW, ch, 36, () => { if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) SystemInfo.Open(url); else Cue(Sfx.Bump); }));
        }
        float by = MathF.Max(y + s.Eulas.Count * (ch + 16) + 30, DiCoverY + DiCoverH - 84);
        DiButton(ds, "接受并安装", DiX + DiW - 340, by, 340, 84, true);
        s.Targets.Add((DiX + DiW - 340, by, 340, 84, 42, () => _ = DiAccept(s)));
    }

    private void DiButton(CanvasDrawingSession ds, string text, float x, float y, float w, float h, bool enabled)
    {
        if (enabled) DlPill(ds, text, x, y, w, h, primary: true);
        else
        {
            ds.FillRoundedRectangle(x, y, w, h, h / 2, h / 2, GfFill3);
            using var f = new CanvasTextFormat { FontFamily = RmFont(text), FontSize = 30, FontWeight = RsWt(text), HorizontalAlignment = CanvasHorizontalAlignment.Center, VerticalAlignment = CanvasVerticalAlignment.Center };
            ds.DrawText(text, new Rect(x, y, w, h), GfLabel3, f);
        }
    }

    private (float X, float Y, float W, float H, float R)? DiFocus(DiState s)
    {
        if (s.Phase == 1 || s.Targets.Count == 0) return null;
        var t = s.Targets[Math.Clamp(s.Sel, 0, s.Targets.Count - 1)];
        return (t.X, t.Y, t.W, t.H, t.R);
    }

    private bool DiMove(DiState s, Direction dir)
    {
        if (s.Phase == 1 || dir is not (Direction.Up or Direction.Down)) return false;
        int j = Math.Clamp(s.Sel + (dir == Direction.Down ? 1 : -1), 0, Math.Max(0, s.Targets.Count - 1));
        if (j == s.Sel) return false;
        s.Sel = j;
        return true;
    }

    private void DiActivate(DiState s)
    {
        if (s.Phase == 1 || s.Targets.Count == 0) { Cue(Sfx.Bump); return; }
        Cue(Sfx.Activate);
        s.Targets[Math.Clamp(s.Sel, 0, s.Targets.Count - 1)].Act();
    }

    private bool DiClick(DiState s, float x, float y)
    {
        if (s.Phase == 1) return false;
        for (int i = 0; i < s.Targets.Count; i++)
        {
            var t = s.Targets[i];
            if (x < t.X || x > t.X + t.W || y < t.Y || y > t.Y + t.H) continue;
            s.Sel = i;
            Cue(Sfx.Activate);
            t.Act();
            return true;
        }
        return false;
    }

    private async Task DiStart(DiState s)
    {
        s.Phase = 1;
        RsPaintSoon();
        Log.Info($"install {s.AppId} into folder {s.Folder} ({s.Size} bytes)");
        if (!await SteamDownloads.Install(s.AppId, s.Folder))
        {
            DiClose(s);
            DiFallback(s.Game);
            return;
        }
        await DiWatch(s);
    }

    /// <summary>等 Steam 的安装流程走到下一步：开始下载 / 要协议 / 要 Steam 自己处理 / 失败。最多 25 秒。</summary>
    private async Task DiWatch(DiState s)
    {
        long until = Environment.TickCount64 + 25_000;
        while (Environment.TickCount64 < until)
        {
            await Task.Delay(300);
            var snap = await SteamDownloads.Poll();
            if (snap?.Inst is not { } i || i.AppId != s.AppId) continue;
            if (i.Started)
            {
                Cue(Sfx.Positive);
                Toast($"开始下载「{s.Game.Title}」");
                DiClose(s);
                await Task.Delay(3000);
                await SteamDownloads.ClearInstall();
                return;
            }
            if (i.State == SteamDownloads.StShowEulas && i.Eulas is { Count: > 0 } eu)
            {
                s.Eulas = eu;
                s.Phase = 2;
                s.Sel = eu.Count;   // 焦点在「接受并安装」
                RsPaintSoon();
                return;
            }
            if (i.Fallback)
            {
                Toast($"「{s.Game.Title}」要在 Steam 里完成安装");
                DiClose(s);
                return;
            }
            if (i.State is SteamDownloads.StFailed or SteamDownloads.StCanceled || i.Error != null)
            {
                Cue(Sfx.Error);
                Toast($"「{s.Game.Title}」没能开始安装{(i.Error is { Length: > 0 } e && e != "failed" ? "：" + e : "")}");
                await SteamDownloads.ClearInstall();
                s.Phase = 0;
                RsPaintSoon();
                return;
            }
        }
        Cue(Sfx.Error);
        Toast($"Steam 没有开始安装「{s.Game.Title}」");
        await SteamDownloads.CancelInstall();
        s.Phase = 0;
        RsPaintSoon();
    }

    private async Task DiAccept(DiState s)
    {
        s.Phase = 1;
        RsPaintSoon();
        if (!await SteamDownloads.AcceptEulas(s.AppId, s.Eulas)) { Cue(Sfx.Error); s.Phase = 2; RsPaintSoon(); return; }
        await DiWatch(s);
    }

    /// <summary>关掉安装页：从下载页「安装」进来的退回下载页，否则整个面板收起。</summary>
    private void DiClose(DiState s)
    {
        if (_rs is not { } rs || rs.Stack.Count == 0 || rs.Stack[^1].Title != "安装") return;
        if (rs.Stack.Count > 1) RsPop(); else RsCloseAll();
    }

}
