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
            if (res != null) { _bgVideoReady[v] = res; _dq.TryEnqueue(() => { if (res == v) return; RwVideoHotSwap(v, res); }); }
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

public sealed partial class WallStage
{
    /// <summary>
    /// 12-18 jinyu：转好的版本出来后别整页重载（会跳回片头、闪一下）——在同一个视频层里换播放器：
    /// 新播放器先跳到旧的当前位置，出了稳定的帧再接管，画面在同一张面上继续，看不出切换。开机底图也一并复制过去。
    /// </summary>
    private void RwVideoHotSwap(string original, string ready)
    {
        if (_rwVideo is not { Disposed: false, Player: { } oldPlayer } st || !string.Equals(st.Path, original, System.StringComparison.OrdinalIgnoreCase))
        {
            RwBgRecheck();
            return;
        }
        var np = new Windows.Media.Playback.MediaPlayer { IsLoopingEnabled = true, IsMuted = true, IsVideoFrameServerEnabled = true, AutoPlay = true };
        int frames = 0; bool seeked = false, done = false;
        np.MediaOpened += (pl, _) =>
        {
            try { pl.PlaybackSession.Position = oldPlayer.PlaybackSession.Position + System.TimeSpan.FromMilliseconds(120); } catch { }
            seeked = true;
        };
        np.MediaFailed += (_, e) => { Log.Warn($"video wallpaper swap: {e.ErrorMessage}"); _dq.TryEnqueue(() => { if (!done) { done = true; np.Dispose(); } }); };
        np.VideoFrameAvailable += (_, _) =>
        {
            if (done) { RwVideoSchedule(st, () => RwVideoFrame(st)); return; }
            if (!seeked || ++frames < 3) return;   // 跳转后头几帧常是黑帧 / 旧显存
            _dq.TryEnqueue(() =>
            {
                if (done) return;
                done = true;
                if (st.Disposed || st.Player != oldPlayer) { np.Dispose(); return; }
                try
                {
                    if (st.PosterFile is { } pf && File.Exists(pf) && RwPosterFile(ready) is { } npf && !File.Exists(npf))
                    {
                        File.Copy(pf, npf, true);
                        if (File.Exists(pf + ".pos")) File.Copy(pf + ".pos", npf + ".pos", true);
                    }
                }
                catch { }
                lock (st)
                {
                    st.Player = np;
                    st.Path = ready;
                    st.PosterFile = RwPosterFile(ready);
                    st.PosterSaved = true;
                }
                if (st.Paused) np.Pause();
                _rwWallKey = RwBgKey(new RwBgSrc(ready, true, false));
                try { oldPlayer.Pause(); oldPlayer.Dispose(); } catch { }
                Log.Info($"video wallpaper swapped to {Path.GetFileName(ready)} at {np.PlaybackSession.Position.TotalSeconds:0.00}s");
            });
        };
        np.Source = Windows.Media.Core.MediaSource.CreateFromUri(new System.Uri(ready));
    }
}

public sealed partial class WallStage
{
    private static string LastVideoFile => Path.Combine(App.CacheDir, "bg-last-video");

    private void RwVideoPrewarm()
    {
        try
        {
            if (_prefs.CocoonBg is not (2 or 3) || Reduced || !File.Exists(LastVideoFile)) return;
            string p = File.ReadAllText(LastVideoFile).Trim();
            if (p.Length == 0 || !File.Exists(p) || RwVideoCrashed(p)) return;
            RwVideoOpen(p);
        }
        catch (System.Exception ex) { Log.Warn($"video prewarm: {ex.Message}"); }
    }
}
