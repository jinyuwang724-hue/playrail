// 12-18 背景视频预处理：WE / 自定义的视频壁纸常是 4K、120 帧（例：鸣潮今汐 3840 宽 120 Hz），
// 游戏库自己硬解原片再逐帧拷贝太重——Intel 驱动会崩（igd10umt64xe 0xc0000005 / 分发器回调 0xc000027b），也费电。
// 超过屏幕宽度或 60 帧的，后台用系统 MediaTranscoder（硬件编码）转一份 1920 宽、60 帧的 H.264 存在缓存里，之后都播这份。
// 转好之前首页用预览图，转好了重新载入背景。
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private static readonly ConcurrentDictionary<string, Task<string?>> _bgVideoPrep = new(System.StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, string> _bgVideoReady = new(System.StringComparer.OrdinalIgnoreCase);

    /// <summary>能直接播的那份：小视频就是原片，大的是转好的缓存；还没转好返回 null（并在后台开始转）。</summary>
    private string? BgVideoPlayable(string video)
    {
        if (_bgVideoReady.TryGetValue(video, out var ready)) return ready;
        if (RwPosterFile(video) is not { } key) return null;
        string cached = Path.Combine(App.CacheDir, "bg-video", Path.GetFileNameWithoutExtension(key) + ".mp4");
        if (File.Exists(cached)) { _bgVideoReady[video] = cached; return cached; }
        if (File.Exists(cached + ".small")) { _bgVideoReady[video] = video; return video; }   // 量过了，不用转
        _bgVideoPrep.GetOrAdd(video, v => Task.Run(() => BgVideoPrep(v, cached)).ContinueWith(t =>
        {
            string? res = t.IsCompletedSuccessfully ? t.Result : null;
            if (res != null) { _bgVideoReady[v] = res; _dq.TryEnqueue(RwBgRecheck); }
            return res;
        }));
        return null;
    }

    private static async Task<string?> BgVideoPrep(string video, string cached)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
            var src = await StorageFile.GetFileFromPathAsync(video);
            var vp = await src.Properties.GetVideoPropertiesAsync();
            uint w = vp.Width, h = vp.Height;
            double fps = 0;
            try
            {
                var props = await src.Properties.RetrievePropertiesAsync(new[] { "System.Video.FrameRate" });
                if (props.TryGetValue("System.Video.FrameRate", out var fr) && fr != null) fps = System.Convert.ToDouble(fr) / 1000;
            }
            catch { }
            Log.Info($"background video {Path.GetFileName(video)}: {w}x{h} {fps:0.#} fps");
            if (w > 0 && w <= 1920 && h <= 1200 && fps > 0 && fps <= 61)
            {
                File.WriteAllText(cached + ".small", "");
                return video;
            }
            float k = w > 0 ? System.Math.Min(1f, 1920f / w) : 1;
            uint ow = (uint)(w * k) & ~1u, oh = (uint)(h * k) & ~1u;
            if (ow == 0 || oh == 0) { ow = 1920; oh = 1080; }
            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
            profile.Audio = null;
            profile.Video.Width = ow;
            profile.Video.Height = oh;
            profile.Video.Bitrate = 12_000_000;
            profile.Video.FrameRate.Numerator = 60;
            profile.Video.FrameRate.Denominator = 1;
            string part = cached + ".part";
            var outFolder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(cached)!);
            var dst = await outFolder.CreateFileAsync(Path.GetFileName(part), CreationCollisionOption.ReplaceExisting);
            var tc = new MediaTranscoder { HardwareAccelerationEnabled = true, AlwaysReencode = true };
            var prep = await tc.PrepareFileTranscodeAsync(src, dst, profile);
            if (!prep.CanTranscode) { Log.Warn($"background video transcode: {prep.FailureReason}"); return null; }
            await prep.TranscodeAsync();
            File.Move(part, cached, true);
            Log.Info($"background video ready {ow}x{oh} 60 fps in {sw.ElapsedMilliseconds} ms: {Path.GetFileName(cached)}");
            return cached;
        }
        catch (System.Exception ex) { Log.Warn($"background video prep {video}: {ex.Message}"); return null; }
    }
}
