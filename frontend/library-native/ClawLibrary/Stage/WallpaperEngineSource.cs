// Wallpaper Engine 当前壁纸（11-28 jinyu：首页背景选「桌面壁纸」时要兼容 Wallpaper Engine）。
//   WE 开着时 Windows 注册表里的壁纸是旧的静态图，真正在桌面上的是 WE 自己画的。这里读 WE 的 config.json
//   找到当前选中的壁纸（selectedwallpapers 里第一块屏的 file），再读那个壁纸的 project.json：
//   视频壁纸给视频文件（首页直接循环播放），场景 / 网页 / 程序壁纸游戏库画不了，给它的预览图。
//   只在 WE 进程在跑时才用（没开 WE 时桌面上就是注册表里那张）。
using System.Diagnostics;
using System.Text.Json.Nodes;

namespace ClawLibrary.Stage;

internal static class WallpaperEngineSource
{
    public sealed record Wall(string Type, string File, bool Video);

    public static bool Running()
    {
        try { return Process.GetProcessesByName("wallpaper64").Length > 0 || Process.GetProcessesByName("wallpaper32").Length > 0; }
        catch { return false; }
    }

    public static Wall? Current()
    {
        if (!Running()) return null;
        foreach (var dir in InstallDirs())
        {
            try
            {
                string cfg = Path.Combine(dir, "config.json");
                if (!File.Exists(cfg)) continue;
                var root = JsonNode.Parse(File.ReadAllText(cfg));
                if (FindSelected(root) is not { } file || file.Length == 0) continue;
                file = file.Replace('/', Path.DirectorySeparatorChar);
                if (Resolve(file) is { } w) return w;
            }
            catch (Exception ex) { Log.Warn($"wallpaper engine config: {ex.Message}"); }
        }
        return null;
    }

    private static Wall? Resolve(string file)
    {
        string? project = null, folder;
        if (Path.GetFileName(file).Equals("project.json", StringComparison.OrdinalIgnoreCase)) { project = file; folder = Path.GetDirectoryName(file); }
        else if (Directory.Exists(file)) { folder = file; project = Path.Combine(file, "project.json"); }
        else folder = Path.GetDirectoryName(file);
        if (project != null && File.Exists(project) && folder != null)
        {
            var p = JsonNode.Parse(File.ReadAllText(project));
            string type = (p?["type"]?.GetValue<string>() ?? "").ToLowerInvariant();
            string? main = p?["file"]?.GetValue<string>();
            string? preview = p?["preview"]?.GetValue<string>();
            if (type == "video" && main != null && File.Exists(Path.Combine(folder, main))) return new Wall(type, Path.Combine(folder, main), true);
            if (main != null && IsImage(main) && File.Exists(Path.Combine(folder, main))) return new Wall(type, Path.Combine(folder, main), false);
            if (preview != null && File.Exists(Path.Combine(folder, preview))) return new Wall(type, Path.Combine(folder, preview), false);
            return null;
        }
        if (!File.Exists(file)) return null;
        return IsVideo(file) ? new Wall("video", file, true) : IsImage(file) ? new Wall("image", file, false) : null;
    }

    public static bool IsVideo(string f) => Path.GetExtension(f).ToLowerInvariant() is ".mp4" or ".webm" or ".mkv" or ".mov" or ".avi" or ".wmv";
    public static bool IsImage(string f) => Path.GetExtension(f).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif" or ".webp" or ".jfif";

    /// <summary>config.json 里任意层级的 selectedwallpapers → 第一个带 file 的对象。</summary>
    private static string? FindSelected(JsonNode? n)
    {
        if (n is JsonObject o)
        {
            foreach (var (k, v) in o)
            {
                if (k.Equals("selectedwallpapers", StringComparison.OrdinalIgnoreCase) && v is JsonObject sel)
                    foreach (var (_, mon) in sel)
                        if (mon?["file"] is JsonValue fv && fv.TryGetValue(out string? f) && !string.IsNullOrEmpty(f)) return f;
                if (FindSelected(v) is { } hit) return hit;
            }
        }
        else if (n is JsonArray a) foreach (var v in a) if (FindSelected(v) is { } hit) return hit;
        return null;
    }

    internal static IEnumerable<string> InstallDirs()
    {
        var libs = new List<string>();
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (k?.GetValue("SteamPath") is string sp && sp.Length > 0)
            {
                sp = sp.Replace('/', Path.DirectorySeparatorChar);
                libs.Add(sp);
                string vdf = Path.Combine(sp, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                    foreach (var line in File.ReadAllLines(vdf))
                    {
                        var t = line.Trim();
                        if (!t.StartsWith("\"path\"")) continue;
                        var parts = t.Split('"', StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 3) libs.Add(parts[^1].Replace(@"\\", @"\"));
                    }
            }
        }
        catch (Exception ex) { Log.Warn($"wallpaper engine steam libs: {ex.Message}"); }
        foreach (var lib in libs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string d = Path.Combine(lib, "steamapps", "common", "wallpaper_engine");
            if (Directory.Exists(d)) yield return d;
        }
        // 进程本身的目录（非 Steam 版 / 装在别处）
        string? exeDir = null;
        try { exeDir = Process.GetProcessesByName("wallpaper64").Concat(Process.GetProcessesByName("wallpaper32")).Select(p => { try { return Path.GetDirectoryName(p.MainModule?.FileName); } catch { return null; } }).FirstOrDefault(d => d != null); }
        catch { }
        if (exeDir != null && Directory.Exists(exeDir)) yield return exeDir;
    }
}
