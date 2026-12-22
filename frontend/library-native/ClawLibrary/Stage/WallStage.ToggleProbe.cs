// 开关动效自测（--state=rectoggle，只读）：在首页上面临时放一张卡片，画两个开关（二级页尺寸 120、右侧栏尺寸 84），
// 用和真实页面一样的 ApHost / ApToggle 重画来切换状态，录下液态玻璃开关的动画。不改任何设置。
using System.Numerics;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Colors = Microsoft.UI.Colors;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    internal async Task RecToggleAsync()
    {
        await Task.Delay(2500);
        string dir = Path.Combine(App.CacheDir, "rec");
        try
        {
            if (_cs == null) throw new InvalidOperationException("no stage");
            float W = 600, H = 260, R = CsRaster;
            var surf = G.Surface((int)MathF.Ceiling(W * R), (int)MathF.Ceiling(H * R));
            var card = G.Sprite(G.C.CreateSurfaceBrush(surf), relative: false);
            card.Size = new Vector2(W, H);
            card.Offset = new Vector3(660, 470, 0);
            _cs.Root.Children.InsertAtTop(card);
            void Paint(bool on)
            {
                using var ds = CanvasComposition.CreateDrawingSession(surf);
                ds.Clear(Colors.Transparent);
                ds.Transform = Matrix3x2.CreateScale(R);
                ds.FillRoundedRectangle(0, 0, W, H, ApCardR, ApCardR, GfCardColor);
                using (ApHost(card, "probe"))
                {
                    ApToggle(ds, 80, 90, 120, on, "big");
                    ApToggle(ds, 400, 90, 84, !on, "small");
                    ApToggle(ds, 80, 190, 120, true, "still-on");
                    ApToggle(ds, 400, 190, 120, false, "still-off");
                }
            }
            Paint(false);
            await Task.Delay(600);
            async Task Clip(string name, bool on)
            {
                var r = new FrameRecorder { Full = true };
                if (!r.Start(HostWindow)) return;
                await Task.Delay(80);
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                Paint(on);
                await Task.Delay(700);
                Log.Info($"rectoggle {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "toggle-" + name), t0)} frames");
            }
            await Clip("on", true);
            await Task.Delay(400);
            await Clip("off", false);
            await Task.Delay(400);
            _cs.Root.Children.Remove(card);
            card.Dispose(); surf.Dispose();
        }
        catch (Exception ex) { Log.Error("rectoggle", ex); }
        Log.Info("rectoggle done");
    }
}
