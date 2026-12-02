// 设置页里只属于游戏库自己的选项（标题样式、开机落在哪、集合、外观、音效……），存在 ui.ini。
// 以前标题样式、动态背景、降低动态效果重启后都回到默认；从这里开始都记下来。
// 写法和 background.ini 一样：key=value，一行一项，NativeAOT 下不用反射。
namespace ClawLibrary.Stage;

public enum BootTarget { Library, ControlCenter, Perf, Gamepad, Display, System, Settings }
public enum AfterLaunch { Keep, Hide }
/// <summary>游戏中回到游戏库：先给「正在游戏」面板，还是直接回墙面（顶上一条「正在游戏」）。</summary>
public enum NowPlayingStyle { Panel, Bar }
public enum SteamShortcutTarget { Library, BigPicture }
/// <summary>首页的样式：展架（底部一排卡盒）/ 叠放（一摞卡盒）/ 海报墙（原来的墙）/ 展台（左边一个大卡盒，排里留空槽）。</summary>
public enum HomeStyle { Shelf, Stack, Wall, Stand, Hero, Row }

public sealed record UiPrefs
{
    public bool StyleB { get; init; }
    /// <summary>空值沿用旧版 styleB；以后按稳定名称保存标题样式。</summary>
    public string TitleStyleKey { get; init; } = "";
    public bool LibraryRail { get; init; } = true;
    /// <summary>竖条 Steam 按钮的目标；默认打开 Steam 库。</summary>
    public SteamShortcutTarget SteamShortcut { get; init; }
    public bool Screensaver { get; init; }
    public int ScreensaverIdleSeconds { get; init; } = 60;
    public int ScreensaverIntervalSeconds { get; init; } = 6;
    public bool Backdrop { get; init; } = true;
    public bool Reduced { get; init; }
    public BootTarget Boot { get; init; }
    public string StartTab { get; init; } = "all";
    /// <summary>集合（竖条页签）的顺序；没列到的排在后面。</summary>
    public string[] TabOrder { get; init; } = Array.Empty<string>();
    public string[] TabsHidden { get; init; } = Array.Empty<string>();
    public bool ShowHiddenGames { get; init; }
    public bool SourceSteam { get; init; } = true;
    /// <summary>Steam 游戏只显示已安装的；默认 false，沿用完整游戏库。</summary>
    public bool SteamInstalledOnly { get; init; }
    public bool SourceXbox { get; init; } = true;
    public bool PreloadSteam { get; init; } = true;
    public bool BackgroundRun { get; init; } = true;
    public bool SourceShortcuts { get; init; } = true;
    public AfterLaunch AfterLaunch { get; init; }
    public NowPlayingStyle NowPlaying { get; init; }
    /// <summary>强调色：-1 = 跟随封面，0… = 固定色（UiPrefs.Accents）。</summary>
    public int Accent { get; init; } = -1;
    /// <summary>Cocoon 渐变主题色：0..7 = CocoonPalette.Presets 预设，-1 = 自定义双色渐变。</summary>
    public int CocoonTheme { get; init; }
    public string CocoonCustomStart { get; init; } = "#86a7fd";
    public string CocoonCustomEnd { get; init; } = "#8037ff";
    public int CocoonHarmony { get; init; } = 1;
    /// <summary>Cocoon 暗色模式（深灰，不是纯黑）。</summary>
    public bool CocoonDark { get; init; }
    /// <summary>首页面板材质（12-02 jinyu）：0 = Cocoon 磨砂，1 = 液态玻璃（照 AndroidLiquidGlass 控制中心款）。</summary>
    public int CocoonGlass { get; init; } = 1;
    /// <summary>Cocoon 首页背景：0 = 游戏封面（焦点游戏的横幅大图），1 = 桌面壁纸（装了 Wallpaper Engine 就用它当前的壁纸），2 = 自定义（图片或视频）。</summary>
    public int CocoonBg { get; init; } = 1;
    /// <summary>单行首页最多放几款（0 = 不限）；Steam / 本地页的排序（0 最近游玩、1 名称、2 游玩时长）和筛选（0 全部、1 已安装、2 玩过、3 没玩过）。</summary>
    public int HomeMax { get; init; } = 12;
    public int GridSort { get; init; }
    public int GridFilter { get; init; }
    public string CocoonBgPath { get; init; } = "";
    public bool Sounds { get; init; }
    public int SoundVolume { get; init; } = 40;
    public int SoundTheme { get; init; }
    public bool MusicEnabled { get; init; }
    public int MusicVolume { get; init; } = 20;
    public string MusicTrack { get; init; } = Data.MusicLibrary.DefaultId;
    public bool MusicLoop { get; init; } = true;
    /// <summary>手动加的游戏文件夹（每个子文件夹一款游戏）。</summary>
    public string[] Folders { get; init; } = Array.Empty<string>();
    /// <summary>全屏体验主页选了「Steam 大屏幕」：游戏库被当主页打开时转去 Steam 大屏幕（替代 AnyFSE）。</summary>
    public bool FseSteam { get; init; }
    /// <summary>游戏库里的导航震动（和 Steam 大屏幕同款）。</summary>
    public bool NavHaptics { get; init; } = true;
    /// <summary>控制中心的游戏库卡显示当前游戏封面；关掉时用图标，底色是当前选中游戏的主题色。</summary>
    public bool LibraryCover { get; init; }
    /// <summary>截图页的排版：0 日历、1 放映、2 冲印。</summary>
    public int ShotsStyle { get; init; }
    /// <summary>墙上的灯光（folia「海报灯光」）：关灯时除焦点 / 展开的卡外每张压 82 % 黑，竖条压 60 %。</summary>
    public bool LightsOn { get; init; } = true;
    /// <summary>海报叠色（folia latticePosterTint*）：开关、用自定义色、自定义色、强度 0–100 %。</summary>
    public bool PosterTint { get; init; } = true;
    public bool PosterTintCustom { get; init; }
    public string PosterTintColor { get; init; } = DefaultTintColor;
    public int PosterTintIntensity { get; init; } = 50;
    public const string DefaultTintColor = "#161419";
    /// <summary>全新安装默认海报墙；ui.ini 里还没有这一项的老用户（装过 0.1.223/0.1.224）保留展架。</summary>
    public HomeStyle Home { get; init; } = FreshInstall ? HomeStyle.Wall : HomeStyle.Shelf;
    /// <summary>插卡启动 / 退卡的音效。</summary>
    public bool InsertSound { get; init; } = true;

    public static readonly (string Name, uint Rgb)[] Accents =
    {
        ("橙", 0xfd8a5a), ("黄", 0xf4e04d), ("青", 0x2dd4bf), ("蓝", 0x60a5fa), ("紫", 0xa78bfa), ("粉", 0xf472b6),
    };

    private static string FilePath => Path.Combine(App.CacheDir, "ui.ini");
    /// <summary>做完的首次启动引导版本（WallStage.OobeVersion）。</summary>
    public int Oobe { get; init; }
    /// <summary>界面语言（zh-CN / en-US）；空 = 还没选过，跟系统。目前只有首次启动引导有英文。</summary>
    public string Lang { get; init; } = "";
    /// <summary>这次启动之前还没有 ui.ini：新装，首次启动引导自动出现。</summary>
    public static readonly bool FreshInstall = !File.Exists(FilePath);

    public static UiPrefs Load()
    {
        var p = new UiPrefs();
        try
        {
            if (!File.Exists(FilePath)) return p;
            foreach (var line in File.ReadAllLines(FilePath))
            {
                var kv = line.Split('=', 2);
                if (kv.Length != 2) continue;
                string v = kv[1];
                string[] List() => v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                p = kv[0] switch
                {
                    "styleB" when bool.TryParse(v, out var b) => p with { StyleB = b },
                    "titleStyle" when v is "D" or "B" or "Folia" or "Quiet" or "Editorial" => p with { TitleStyleKey = v },
                    "libraryRail" when bool.TryParse(v, out var b) => p with { LibraryRail = b },
                    "steamShortcut" when Enum.TryParse<SteamShortcutTarget>(v, out var e) && Enum.IsDefined(e) => p with { SteamShortcut = e },
                    "screensaver" when bool.TryParse(v, out var b) => p with { Screensaver = b },
                    "screensaverIdleSeconds" when int.TryParse(v, out var i) => p with { ScreensaverIdleSeconds = Math.Clamp(i, 15, 900) },
                    "screensaverIntervalSeconds" when int.TryParse(v, out var i) => p with { ScreensaverIntervalSeconds = Math.Clamp(i, 3, 60) },
                    "backdrop" when bool.TryParse(v, out var b) => p with { Backdrop = b },
                    "reduced" when bool.TryParse(v, out var b) => p with { Reduced = b },
                    "boot" when Enum.TryParse<BootTarget>(v, out var e) && Enum.IsDefined(e) => p with { Boot = e },
                    "startTab" => p with { StartTab = v },
                    "tabOrder" => p with { TabOrder = List() },
                    "tabsHidden" => p with { TabsHidden = List() },
                    "showHidden" when bool.TryParse(v, out var b) => p with { ShowHiddenGames = b },
                    "sourceSteam" when bool.TryParse(v, out var b) => p with { SourceSteam = b },
                    "steamInstalledOnly" when bool.TryParse(v, out var b) => p with { SteamInstalledOnly = b },
                    "sourceXbox" when bool.TryParse(v, out var b) => p with { SourceXbox = b },
                    "preloadSteam" when bool.TryParse(v, out var b) => p with { PreloadSteam = b },
                    "backgroundRun" when bool.TryParse(v, out var b) => p with { BackgroundRun = b },
                    "sourceShortcuts" when bool.TryParse(v, out var b) => p with { SourceShortcuts = b },
                    "afterLaunch" when Enum.TryParse<AfterLaunch>(v, out var e) && Enum.IsDefined(e) => p with { AfterLaunch = e },
                    "nowPlaying" when Enum.TryParse<NowPlayingStyle>(v, out var np) && Enum.IsDefined(np) => p with { NowPlaying = np },
                    "accent" when int.TryParse(v, out var i) => p with { Accent = Math.Clamp(i, -1, Accents.Length - 1) },
                    "cocoonTheme" when int.TryParse(v, out var i) => p with { CocoonTheme = Math.Clamp(i, -1, CocoonPalette.Presets.Length - 1) },
                    "cocoonStart" when v.Length == 7 && v[0] == '#' && v.Skip(1).All(Uri.IsHexDigit) => p with { CocoonCustomStart = v.ToLowerInvariant() },
                    "cocoonEnd" when v.Length == 7 && v[0] == '#' && v.Skip(1).All(Uri.IsHexDigit) => p with { CocoonCustomEnd = v.ToLowerInvariant() },
                    "cocoonBg" when int.TryParse(v, out var i) => p with { CocoonBg = Math.Clamp(i, 0, 2) },
                    "cocoonBgPath" => p with { CocoonBgPath = v },
                    "homeMax" when int.TryParse(v, out var hm) => p with { HomeMax = Math.Clamp(hm, 0, 200) },
                    "gridSort" when int.TryParse(v, out var gs) => p with { GridSort = Math.Clamp(gs, 0, 2) },
                    "gridFilter" when int.TryParse(v, out var gf) => p with { GridFilter = Math.Clamp(gf, 0, 3) },
                    "cocoonDark" when bool.TryParse(v, out var b) => p with { CocoonDark = b },
                    "cocoonGlass" when int.TryParse(v, out var i) => p with { CocoonGlass = Math.Clamp(i, 0, 1) },
                    "cocoonHarmony" when int.TryParse(v, out var i) => p with { CocoonHarmony = Math.Clamp(i, 0, 3) },
                    "sounds" when bool.TryParse(v, out var b) => p with { Sounds = b },
                    "soundVolume" when int.TryParse(v, out var i) => p with { SoundVolume = Math.Clamp(i, 0, 100) },
                    "soundTheme" when int.TryParse(v, out var i) => p with { SoundTheme = Math.Clamp(i, 0, 2) },
                    "musicEnabled" when bool.TryParse(v, out var b) => p with { MusicEnabled = b },
                    "musicVolume" when int.TryParse(v, out var i) => p with { MusicVolume = Math.Clamp(i, 0, 100) },
                    "musicTrack" when v.Length > 0 => p with { MusicTrack = v },
                    "musicLoop" when bool.TryParse(v, out var b) => p with { MusicLoop = b },
                    "fseSteam" when bool.TryParse(v, out var b) => p with { FseSteam = b },
                    "navHaptics" when bool.TryParse(v, out var b) => p with { NavHaptics = b },
                    "libraryCover" when bool.TryParse(v, out var b) => p with { LibraryCover = b },
                    "shotsStyle" when int.TryParse(v, out var i) => p with { ShotsStyle = Math.Clamp(i, 0, 2) },
                    "lightsOn" when bool.TryParse(v, out var b) => p with { LightsOn = b },
                    "posterTint" when bool.TryParse(v, out var b) => p with { PosterTint = b },
                    "posterTintCustom" when bool.TryParse(v, out var b) => p with { PosterTintCustom = b },
                    "posterTintColor" when v.Length == 7 && v[0] == '#' && v.Skip(1).All(Uri.IsHexDigit) => p with { PosterTintColor = v.ToLowerInvariant() },
                    "posterTintIntensity" when int.TryParse(v, out var i) => p with { PosterTintIntensity = Math.Clamp(i, 0, 100) },
                    "oobe" when int.TryParse(v, out var i) => p with { Oobe = Math.Max(0, i) },
                    "lang" when v is "zh-CN" or "en-US" => p with { Lang = v },
                    "homeStyle" when Enum.TryParse<HomeStyle>(v, out var hs) && Enum.IsDefined(hs) => p with { Home = hs },
                    "insertSound" when bool.TryParse(v, out var b) => p with { InsertSound = b },
                    "folders" => p with { Folders = v.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) },
                    _ => p,
                };
            }
        }
        catch (Exception ex) { Log.Warn($"ui prefs load: {ex.Message}"); }
        return p;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(App.CacheDir);
            File.WriteAllLines(FilePath + ".tmp", new[]
            {
                $"styleB={StyleB}", $"backdrop={Backdrop}", $"reduced={Reduced}", $"boot={Boot}", $"startTab={StartTab}",
                $"titleStyle={TitleStyleKey}", $"libraryRail={LibraryRail}", $"screensaver={Screensaver}",
                $"steamShortcut={SteamShortcut}",
                $"screensaverIdleSeconds={ScreensaverIdleSeconds}", $"screensaverIntervalSeconds={ScreensaverIntervalSeconds}",
                $"tabOrder={string.Join(',', TabOrder)}", $"tabsHidden={string.Join(',', TabsHidden)}", $"showHidden={ShowHiddenGames}",
                $"sourceSteam={SourceSteam}", $"steamInstalledOnly={SteamInstalledOnly}", $"sourceShortcuts={SourceShortcuts}", $"afterLaunch={AfterLaunch}", $"nowPlaying={NowPlaying}",
                $"sourceXbox={SourceXbox}", $"preloadSteam={PreloadSteam}", $"backgroundRun={BackgroundRun}",
                $"accent={Accent}", $"cocoonTheme={CocoonTheme}", $"cocoonStart={CocoonCustomStart}", $"cocoonEnd={CocoonCustomEnd}", $"cocoonHarmony={CocoonHarmony}", $"cocoonDark={CocoonDark}", $"cocoonGlass={CocoonGlass}", $"cocoonBg={CocoonBg}", $"cocoonBgPath={CocoonBgPath}", $"homeMax={HomeMax}", $"gridSort={GridSort}", $"gridFilter={GridFilter}", $"sounds={Sounds}", $"soundVolume={SoundVolume}", $"folders={string.Join('|', Folders)}", $"fseSteam={FseSteam}", $"navHaptics={NavHaptics}", $"libraryCover={LibraryCover}", $"shotsStyle={ShotsStyle}",
                $"soundTheme={SoundTheme}", $"musicEnabled={MusicEnabled}", $"musicVolume={MusicVolume}", $"musicTrack={MusicTrack}", $"musicLoop={MusicLoop}",
                $"lightsOn={LightsOn}", $"posterTint={PosterTint}", $"posterTintCustom={PosterTintCustom}", $"posterTintColor={PosterTintColor}", $"posterTintIntensity={PosterTintIntensity}", $"oobe={Oobe}", $"lang={Lang}", $"homeStyle={Home}", $"insertSound={InsertSound}",
            });
            File.Move(FilePath + ".tmp", FilePath, true);
        }
        catch (Exception ex) { Log.Warn($"ui prefs save: {ex.Message}"); }
    }
}
