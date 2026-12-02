// 动态封面自测（--state=recanim，只读，会联网下载动图到缓存）：单行首页焦点停在前几款 Steam 游戏上，
// 等动图找到、解完帧，各录 1 秒（ani-<n>），日志记有没有、几帧、解帧用时。
using ClawLibrary.Engine;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    internal async Task RecAnimAsync()
    {
        await Task.Delay(2500);
        string dir = Path.Combine(App.CacheDir, "rec");
        try
        {
            if (_cs?.Page is not { Style: HomeStyle.Row } p) throw new InvalidOperationException("not row home");
            for (int k = 0; k < 4 && p.Sel < p.Items.Count; k++)
            {
                var g = p.Items[p.Sel];
                var t0 = System.Diagnostics.Stopwatch.StartNew();
                CsNoteSpot();
                while (t0.ElapsedMilliseconds < 20000 && (_an?.Frames == null || _an.Case.Item != g)) await Task.Delay(200);
                Log.Info($"recanim {g.Title} ({g.Platform}:{g.Id}): {(_an?.Frames is { } f && _an.Case.Item == g ? $"{f.Count} frames after {t0.ElapsedMilliseconds} ms" : "none")}");
                if (_an?.Frames != null)
                {
                    await Task.Delay(600);
                    var r = new FrameRecorder { Full = true };
                    if (r.Start(HostWindow))
                    {
                        await Task.Delay(1000);
                        Log.Info($"recanim rec {k}: {await r.StopAndSaveAsync(Path.Combine(dir, "ani-" + k), System.Diagnostics.Stopwatch.GetTimestamp())} frames");
                    }
                }
                Move(Direction.Right); await Task.Delay(500);
            }
        }
        catch (Exception ex) { Log.Error("recanim", ex); }
        Log.Info("recanim done");
    }
}
