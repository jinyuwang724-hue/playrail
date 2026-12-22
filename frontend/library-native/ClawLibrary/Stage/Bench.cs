// 录屏自测（--state=…）：把界面摆到某个状态录静帧 / 逐帧（FrameRecorder），只给 Cocoon 界面用。
using ClawLibrary.Engine;

namespace ClawLibrary.Stage;

public static class Bench
{
    public static async Task StateAsync(WallStage s, string state)
    {
        try
        {
            await Task.Delay(1800);
            // --dark：录屏自测期间临时开 Cocoon 暗色模式，跑完恢复
            bool darkProbe = Program.Args.Contains("--dark"), darkWas = s.ProbeDark(darkProbe ? true : null);
            try {
            switch (state)
            {
                case "fps": await s.FpsAllAsync(); break;
                case "fps2": await s.FpsShortAsync(); break;
                case "fpsab": await s.FpsAbAsync(); break;
                case "recrow": await s.RecRowAsync(); break;
                case "recside": await s.RecSideAsync(); break;
                case "recscan": await s.RecScanAsync(); break;
                case "rechd": await s.RecHdAsync(); break;
                case "rec1p": await s.RecOnePageAsync(); break;
                case "recstore": await s.RecStoreAsync(); break;
                case "recstoreart": ClawLibrary.Data.SteamStore.TestVanity = "nextfest"; await s.RecStoreAsync(); break;
                case "reclg": await s.RecLgAsync(); break;
                case "reclgd": await s.RecLgDownAsync(); break;
                case "reclgdfps": await s.RecLgDownFpsAsync(); break;
                case "lgprof": await s.LgProfAsync(); break;
                case "lgstay": await s.LgStayAsync(); break;
                case "recmd": await s.RecMdAsync(); break;
                case "lgidle": await s.LgIdleAsync(); break;
                case "reccur": await s.RecCurAsync(); break;
                case "reclgab": await s.RecLgAbAsync(); break;
                case "reccur2": await s.RecCur2Async(); break;
                case "recleft": await s.RecLeftAsync(); break;
                case "recset": await s.RecSetAsync(); break;
                case "recflick": await s.RecFlickAsync(); break;
                case "recakey": await s.RecAkeyAsync(); break;
                case "recgpc": await s.RecGpcAsync(); break;
                case "recpads": await s.RecPadsAsync(); break;
                case "recalbum": await s.RecAlbumAsync(); break;
                case "recplay": await s.RecPlayAsync(); break;
                case "recach": await s.RecAchAsync(); break;
                case "recachsw": await s.RecAchSwitchAsync(); break;
                case "recbt": await s.RecBtAsync(); break;
                case "recdl": await s.RecDlAsync(); break;
                case "recfocus": await s.RecFocusAsync(); break;
                case "recsearch": await s.RecSearchAsync(); break;
                case "recsearchwords": await s.RecSearchWordsAsync(); break;
                case "recsearchime": await s.RecSearchImeAsync(); break;
                case "rectoggle": await s.RecToggleAsync(); break;
                case "recback": await s.RecBackAsync(); break;
                case "recsidelook": await s.RecSideLookAsync(); break;
                case "recsideoc": await s.RecSideOcAsync(); break;
                case "recbigcap": await s.RecBigCapAsync(); break;
                case "recbattery": await s.RecBatteryAsync(); break;
                case "recart": await s.RecArtAsync(); break;
                case "recuse": await s.RecUseAsync(); break;
                case "recsys": await s.RecSysAsync(); break;
                case "recgfx": await s.RecGfxAsync(); break;
                case "recupd": await s.RecUpdAsync(); break;
                case "recflow": await s.RecFlowAsync(); break;
                case "recvendor": await s.RecVendorAsync(); break;
                case "recvendorclip": await s.RecVendorClipAsync(); break;
                case "recaudit": await s.RecAuditAsync(press: true); break;
                case "recauditlist": await s.RecAuditAsync(press: false); break;
                case "recauditset": await s.RecAuditAsync(press: true, new[] { "set" }); break;
                case "recauditpad": await s.RecAuditAsync(press: true, new[] { "pad" }); break;
                case "recauditgame": await s.RecAuditAsync(press: true, new[] { "game" }); break;
                case "recauditdisp": await s.RecAuditAsync(press: true, new[] { "game", "disp", "specials" }, full: true); break;
                case "recpress":
                {
                    var lines = File.ReadAllLines(Path.Combine(App.CacheDir, "rec", "press.txt")).Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
                    WallStage.AuditPressOnly = new HashSet<string>(lines.Skip(1));
                    await s.RecAuditAsync(press: true, lines[0].Split(','), full: true);
                    break;
                }
                case "recauditfull": await s.RecAuditAsync(press: true, new[] { "game", "pad", "perf", "disp", "sys", "set" }, full: true); break;
                case "recanim": await s.RecAnimAsync(); break;
                case "recaccent": await s.RecAccentAsync(); break;
                case "recdarkmenu": await s.RecDarkMenuAsync(); break;
                case "recdarkfade": await s.RecDarkFadeAsync(); break;
                case "recbg": await s.RecBgAsync(); break;
                case "recgaps": await s.RecGapsAsync(); break;
                case "recadd": await s.RecAddAsync(); break;
                case "gstest": s.DemoGameSessionProbe(); break;
                case "npattach": s.DemoAttachRunningGame(); break;
            }
            } finally { if (darkProbe) s.ProbeDark(darkWas); }
            Log.Info($"state {state} reached");
        }
        catch (Exception ex) { Log.Error("state", ex); }
    }
}
