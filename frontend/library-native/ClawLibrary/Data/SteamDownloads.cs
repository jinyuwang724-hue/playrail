// 下载页的数据：全部通过 Steam 自己界面里的 SteamClient 接口（见 SteamCdp），不打开任何 Steam 窗口。
//   进度：SteamClient.Downloads.RegisterForDownloadOverview / RegisterForDownloadItems。每台电脑各一份，本机的 remote_client_id 是 "0"
//     （同一个账号的别的电脑、Steam Deck 也会推过来，只看 "0"）。回调挂一次，结果存在 window.__clawDl 里，这边每秒读一次快照。
//   安装：Steam 自己的安装流程在一个 webpack 模块里（有 BShowDiskSettingsForInstall / StartRequestedInstall / InstallApp 的那个对象，
//     2026-12-16 是模块 65691 导出 I；按方法形状找，不认编号）。桌面版或者有两个以上库目录时它一定弹「选磁盘」窗口。
//     我们在那个实例上盖几个方法：只对我们发起的那一款，不弹磁盘 / 兼容性窗口，GetInstallManager 返回空（窗口不渲染），
//     StartRequestedInstall 先 SetInstallFolder(选的盘) 再 ContinueInstall。许可协议（EULA）那一步的流程类
//     （有 StartEulaFlow / ContinueEula 的类，模块 27463 导出 b）也盖住 Start：读出协议列表交给我们的界面，用户按「接受」后才
//     MarkEulaAccepted + ContinueInstall。要 CD Key / 密码等少见的步骤不接管，放回 Steam 自己的窗口。
//   卸载：SteamClient.Installs.OpenUninstallWizard([appid], "0", true)——第三个参数 true 就是 Steam 自己确认框按下「卸载」后的调用，不再弹窗。
//   记录：Steam 的下载列表重启就清空，装好 / 更新好 / 卸载的记一笔在 downloads.jsonl（游戏库缓存目录）。
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClawLibrary.Data;

public static class SteamDownloads
{
    public sealed class Item
    {
        public uint AppId;
        public string Name = "";
        public bool Active, Paused, Completed;
        public int Queue = -1;
        public long Done, Total, CompletedTime, Deferred;
        /// <summary>这一次是新装（不是更新）：Steam 下载时 update_is_install 记下来的。</summary>
        public bool Install;
        public string? Error;
    }

    public sealed class Overview
    {
        public uint AppId;
        public bool Paused, Install;
        /// <summary>正在下的是创意工坊内容（游戏本体已经装好，Steam 接着下订阅的工坊物品）。</summary>
        public bool Workshop;
        public long Speed, Peak, Disk, Done, Total;
        public double Percent;
        public int Eta = -1;
        /// <summary>最近的网速采样（字节 / 秒，旧 → 新），速度曲线用。</summary>
        public long[] History = Array.Empty<long>();
    }

    public sealed class Folder
    {
        public int Index;
        public string Path = "", Drive = "";
        public long Free, Capacity;
        public bool Default;
        public Dictionary<uint, long> AppSizes = new();
    }

    public sealed class Eula { public string Id = "", Url = "", Version = ""; }

    /// <summary>C# 字符串 → JS 字符串字面量（不用 JsonSerializer：NativeAOT 下反射序列化不可用）。</summary>
    private static string JsStr(string v)
    {
        var sb = new System.Text.StringBuilder("\"");
        foreach (char ch in v)
        {
            if (ch == '"' || ch == '\\') sb.Append('\\').Append(ch);
            else if (ch < 0x20 || ch == '\u2028' || ch == '\u2029') sb.Append($"\\u{(int)ch:x4}");
            else sb.Append(ch);
        }
        return sb.Append('"').ToString();
    }

    public sealed class InstallState
    {
        public uint AppId;
        public int State = -1;
        public bool Started, Fallback;
        public string? Error;
        public List<Eula>? Eulas;
    }

    public sealed class Snapshot
    {
        public Overview? Ov;
        public List<Item> Items = new();
        public InstallState? Inst;
    }

    public sealed class Record
    {
        public uint AppId;
        public string Name = "";
        /// <summary>install / update / uninstall</summary>
        public string Kind = "";
        public long Bytes, Time;
    }

    // Steam 安装状态（EInstallMgrState）
    public const int StNone = 0, StShowConfig = 7, StShowEulas = 8, StComplete = 14, StFailed = 15, StCanceled = 16;

    // ---------------- 脚本 ----------------

    /// <summary>挂回调 + 盖安装流程的方法（每次 Steam 界面重载后第一次读快照时做一次）。</summary>
    private const string Boot = """
const w=window;let st=w.__clawDl;
if(!st||st.v!==1){
 st=w.__clawDl={v:1,ov:{},items:{},kind:{},inst:null,patched:false};
 SteamClient.Downloads.RegisterForDownloadOverview(o=>{st.ov[o.remote_client_id]=o;if(o.remote_client_id==='0'&&o.update_appid)st.kind[o.update_appid]=!!o.update_is_install;});
 SteamClient.Downloads.RegisterForDownloadItems((a,b)=>{for(const c of (b||[]))st.items[c.remote_client_id]=c.item_data;});
 SteamClient.Installs.RegisterForShowInstallWizard(N=>{const c=st.inst;if(!c)return;
  const hit=N.currentAppID==c.appid||(N.rgApps||[]).some(x=>x.nAppID==c.appid);
  if(!hit&&N.eInstallState!==0)return;
  c.state=N.eInstallState;c.at=Date.now();
  if(N.eInstallState===7)c.req=N.nDiskSpaceRequired;
  if([4,6,11,12,13].includes(N.eInstallState)&&!c.started)c.fallback=true;
  if(N.eInstallState===15)c.err=N.strError||'failed';});
}
if(!st.patched){
 let req;w.webpackChunksteamui.push([[Symbol()],{},r=>{req=r}]);
 let ga=null,eu=null;
 for(const id of Object.keys(req.m)){let m;try{m=req(id)}catch(e){continue}
  if(!m||typeof m!=='object')continue;
  for(const k of Object.keys(m)){let v;try{v=m[k]}catch(e){continue}
   if(!ga&&v&&typeof v==='object'&&typeof v.BShowDiskSettingsForInstall==='function'&&typeof v.StartRequestedInstall==='function'&&typeof v.InstallApp==='function')ga=v;
   if(!eu&&typeof v==='function'&&v.prototype&&typeof v.prototype.StartEulaFlow==='function'&&typeof v.prototype.ContinueEula==='function')eu=v;}
  if(ga&&eu)break;}
 if(ga){
  const p=Object.getPrototypeOf(ga);
  const mine=()=>{const c=st.inst;return c&&!c.started&&!c.fallback?c:null;};
  ga.BShowDiskSettingsForInstall=function(N){const c=mine();return c&&(N.rgApps||[]).some(x=>x.nAppID==c.appid)?false:p.BShowDiskSettingsForInstall.call(this,N)};
  ga.BShowDeckCompatForInstall=function(a,b){const c=mine();return c&&a==c.appid?false:p.BShowDeckCompatForInstall.call(this,a,b)};
  ga.StartRequestedInstall=async function(){const c=mine();
   if(c&&this.m_unAppIDExpectedInstall==c.appid){c.started=true;try{if(c.folder>=0)await SteamClient.Installs.SetInstallFolder(c.folder)}catch(e){c.err=String(e)}}
   await SteamClient.Installs.ContinueInstall();this.ResetInstallState();};
  ga.GetInstallManager=function(){const m=this.m_InstallManager;const c=st.inst;
   if(m&&c&&!c.fallback&&(m.currentAppID==c.appid||(m.rgApps||[]).some(x=>x.nAppID==c.appid)))return null;return m;};
  st.ga=ga;
 }
 if(eu){const ps=eu.prototype.Start;
  eu.prototype.Start=function(){const c=st.inst;
   if(c&&!c.fallback&&this.m_AppID==c.appid){const id=this.m_AppID;SteamClient.Apps.LoadEula(id).then(v=>{c.eulas=(v||[]).map(e=>({id:String(e.id),url:String(e.url||''),version:String(e.version)}));c.state=8;});return;}
   return ps.call(this);};
  st.eu=true;
 }
 st.patched=!!ga;
}
""";

    private const string SnapshotJs = "(()=>{" + Boot + """
const slimP=t=>{let d=0,n=0;for(const u of (t||[])){const p=(u.progress||[])[2];if(p&&p.bytes_total>0){d+=p.bytes_in_progress;n+=p.bytes_total;}}return [d,n];};
const ov=st.ov['0']||null,items=st.items['0']||[];
const ids=new Set(items.map(i=>i.appid));if(ov&&ov.update_appid)ids.add(ov.update_appid);if(st.inst)ids.add(st.inst.appid);
const names={};for(const id of ids){const o=appStore.GetAppOverviewByAppID(id);names[id]=o?o.display_name:'';}
let o2=null;
if(ov){const p=(ov.progress||[])[2]||{};
 o2={a:ov.update_appid,p:!!ov.paused,i:!!ov.update_is_install,w:!!ov.update_is_workshop,s:ov.update_network_bytes_per_second,k:ov.update_peak_network_bytes_per_second,d:ov.update_disc_bytes_per_second,
  pc:ov.overall_percent_complete,e:ov.overall_estimated_time_remaining_sec,dn:p.bytes_in_progress||0,t:p.bytes_total||0,
  h:(ov.history||[]).filter(x=>!x.is_upload).slice(-90).map(x=>x.network_bytes_per_second)};}
const it=items.map(i=>{const [d,n]=slimP(i.update_type_info);return {a:i.appid,ac:i.active,p:i.paused,c:i.completed,q:i.queue_index,ct:i.completed_time,df:i.deferred_time,dn:d,t:n,er:i.update_error||'',i:st.kind[i.appid]===true};});
const c=st.inst;
return JSON.stringify({ov:o2,items:it,names,patched:st.patched,inst:c&&{a:c.appid,s:c.state,st:!!c.started,fb:!!c.fallback,er:c.err||null,eu:c.eulas||null}});
})()
""";

    // ---------------- 读 ----------------

    public static async Task<Snapshot?> Poll()
    {
        JsonNode? raw;
        try { raw = await SteamCdp.Eval(SnapshotJs); }
        catch (Exception ex) { LogOnce("poll", ex.Message); return null; }
        if (raw is not JsonValue v || !v.TryGetValue(out string? text)) return null;
        var j = JsonNode.Parse(text)!;
        var names = j["names"] as JsonObject;
        string Name(uint id) => (string?)names?[id.ToString()] ?? "";
        var snap = new Snapshot();
        if (j["ov"] is JsonObject o)
        {
            snap.Ov = new Overview
            {
                AppId = (uint)(long)o["a"]!, Paused = (bool)o["p"]!, Install = (bool)o["i"]!, Workshop = (bool?)o["w"] ?? false,
                Speed = L(o["s"]), Peak = L(o["k"]), Disk = L(o["d"]), Percent = (double?)o["pc"] ?? 0, Eta = (int?)(double?)o["e"] ?? -1,
                Done = L(o["dn"]), Total = L(o["t"]),
                History = (o["h"] as JsonArray)?.Select(L).ToArray() ?? Array.Empty<long>(),
            };
        }
        foreach (var n in (j["items"] as JsonArray) ?? new JsonArray())
        {
            if (n is not JsonObject i) continue;
            uint id = (uint)L(i["a"]);
            snap.Items.Add(new Item
            {
                AppId = id, Name = Name(id), Active = (bool)i["ac"]!, Paused = (bool)i["p"]!, Completed = (bool)i["c"]!,
                Queue = (int)L(i["q"]), CompletedTime = L(i["ct"]), Deferred = L(i["df"]), Done = L(i["dn"]), Total = L(i["t"]),
                Error = (string?)i["er"] is { Length: > 0 } er ? er : null, Install = (bool?)i["i"] ?? false,
            });
        }
        if (j["inst"] is JsonObject s)
        {
            snap.Inst = new InstallState
            {
                AppId = (uint)L(s["a"]), State = (int)L(s["s"]), Started = (bool)s["st"]!, Fallback = (bool)s["fb"]!, Error = (string?)s["er"],
                Eulas = (s["eu"] as JsonArray)?.Select(e => new Eula { Id = (string?)e?["id"] ?? "", Url = (string?)e?["url"] ?? "", Version = (string?)e?["version"] ?? "" }).ToList(),
            };
        }
        Remember(snap);
        return snap;
    }

    private static long L(JsonNode? n) => n == null ? 0 : n.GetValueKind() == JsonValueKind.Number ? (long)(double)n : long.TryParse((string?)n, out var x) ? x : 0;

    public static async Task<List<Folder>> Folders()
    {
        const string js = """
(async()=>{const f=await SteamClient.InstallFolder.GetInstallFolders();
return JSON.stringify(f.filter(x=>x.bIsMounted).map(x=>({i:x.nFolderIndex,p:x.strFolderPath,d:x.strDriveName,f:x.nFreeSpace,c:x.nCapacity,df:!!x.bIsDefaultFolder,a:(x.vecApps||[]).map(a=>[a.nAppID,a.nUsedSize])})));})()
""";
        var list = new List<Folder>();
        try
        {
            if (await SteamCdp.Eval(js) is JsonValue v && v.TryGetValue(out string? text))
                foreach (var n in (JsonNode.Parse(text) as JsonArray) ?? new JsonArray())
                {
                    var f = new Folder { Index = (int)L(n?["i"]), Path = (string?)n?["p"] ?? "", Drive = (string?)n?["d"] ?? "", Free = L(n?["f"]), Capacity = L(n?["c"]), Default = (bool?)n?["df"] ?? false };
                    foreach (var a in (n?["a"] as JsonArray) ?? new JsonArray()) f.AppSizes[(uint)L(a?[0])] = L(a?[1]);
                    list.Add(f);
                }
        }
        catch (Exception ex) { LogOnce("folders", ex.Message); }
        return list;
    }

    /// <summary>
    /// 不问 Steam、直接读 libraryfolders.vdf 得到的库目录（键就是 Steam 的 nFolderIndex），剩余空间看盘。
    /// 安装页先用它画出来（12-17 jinyu：安装页不该有白屏），Steam 的回来了再换。默认目录这里不知道，先当第一个。
    /// </summary>
    public static List<Folder> LocalFolders(string? root)
    {
        var list = new List<Folder>();
        if (root == null) return list;
        try
        {
            var lf = System.IO.Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(lf)) return list;
            var folders = TextVdf.Parse(File.ReadAllText(lf, System.Text.Encoding.UTF8)).Path("libraryfolders");
            if (folders == null) return list;
            foreach (var (key, node) in folders.Children)
            {
                if (!int.TryParse(key, out var idx) || node.Value("path") is not { Length: > 0 } p || !Directory.Exists(p)) continue;
                var di = new DriveInfo(System.IO.Path.GetPathRoot(p)!);
                list.Add(new Folder { Index = idx, Path = p, Drive = di.Name.TrimEnd('\\'), Free = di.AvailableFreeSpace, Capacity = di.TotalSize, Default = idx == 0 });
            }
        }
        catch (Exception ex) { LogOnce("local folders", ex.Message); }
        return list.OrderBy(f => f.Index).ToList();
    }

    /// <summary>装这款要占多少磁盘（Steam 安装窗口里的「所需空间」）；读不到返回 0。</summary>
    public static async Task<long> SizeOf(uint appid)
    {
        string js = "(async()=>{return await new Promise(r=>{let h=null;const t=setTimeout(()=>{h&&h.unregister();r(0)},6000);"
                  + $"h=SteamClient.Apps.RegisterForAppDetails({appid},d=>{{if(d&&d.lDiskSpaceRequiredBytes!==undefined){{clearTimeout(t);h&&h.unregister();r(String(d.lDiskSpaceRequiredBytes))}}}});}});}})()";
        try { return L(await SteamCdp.Eval(js, 8000)); }
        catch (Exception ex) { LogOnce("size", ex.Message); return 0; }
    }

    // ---------------- 动作 ----------------

    private static async Task<bool> Run(string js, string what)
    {
        try { await SteamCdp.Eval("(()=>{" + js + ";return true;})()"); return true; }
        catch (Exception ex) { Log.Warn($"steam downloads {what}: {ex.Message}"); return false; }
    }

    public static Task<bool> PauseAll() => Run("SteamClient.Downloads.EnableAllDownloads(false,'0')", "pause all");
    public static Task<bool> ResumeAll() => Run("SteamClient.Downloads.EnableAllDownloads(true,'0')", "resume all");
    public static Task<bool> Update(uint id) => Run($"SteamClient.Downloads.QueueAppUpdate({id},'0')", "update");
    public static Task<bool> Resume(uint id) => Run($"SteamClient.Downloads.ResumeAppUpdate({id},'0');SteamClient.Downloads.EnableAllDownloads(true,'0')", "resume");
    public static Task<bool> MoveToFront(uint id) => Run($"SteamClient.Downloads.SetQueueIndex({id},0,'0');SteamClient.Downloads.EnableAllDownloads(true,'0')", "front");
    public static Task<bool> Remove(uint id) => Run($"SteamClient.Downloads.RemoveFromDownloadList({id},'0')", "remove");

    /// <summary>
    /// 开始装：盖好 Steam 的安装流程后 InstallApp(appid)。返回 false = 没能接管（Steam 界面版本变了），调用方再走 steam://install。
    /// 之后看快照里的 Inst：Started = 已经交给 Steam 下载；State 8 + Eulas = 等用户接受许可协议；Fallback = 需要 Steam 自己的窗口。
    /// </summary>
    public static async Task<bool> Install(uint appid, int folderIndex)
    {
        try
        {
            await Poll();   // 先跑一次 Boot，挂回调、盖方法
            var r = await SteamCdp.Eval("(()=>{const st=window.__clawDl;if(!st||!st.ga)return 'nopatch';"
                + $"st.inst={{appid:{appid},folder:{folderIndex},state:-1,started:false,fallback:false,t:Date.now()}};"
                + $"st.ga.InstallApp({appid},'0');return 'ok';}})()");
            return (string?)r == "ok";
        }
        catch (Exception ex) { Log.Warn($"steam install {appid}: {ex.Message}"); return false; }
    }

    public static Task<bool> AcceptEulas(uint appid, IEnumerable<Eula> eulas)
    {
        string marks = string.Concat(eulas.Select(e => $"SteamClient.Apps.MarkEulaAccepted({appid},{JsStr(e.Id)},{JsStr(e.Version)});"));
        return Run(marks + "SteamClient.Installs.ContinueInstall()", "eula");
    }

    public static Task<bool> CancelInstall() => Run("SteamClient.Installs.CancelInstall();const st=window.__clawDl;if(st)st.inst=null", "cancel install");

    /// <summary>安装流程走完了（开始下载 / 取消 / 失败）：清掉我们的标记，Steam 别的安装照常弹它自己的窗口。</summary>
    public static Task<bool> ClearInstall() => Run("const st=window.__clawDl;if(st)st.inst=null", "clear install");

    /// <summary>
    /// 卸载，等 Steam 真的卸掉了才返回 true（12-17：Wallpaper Engine 装完本体后 Steam 接着下 50 GB 创意工坊内容，
    /// 这时直接卸载，Steam 卡在「正在停止下载」，游戏根本没卸，我们这边却记成「已卸载」）。
    /// 做法：这款还在下载列表里（正在下 / 排队 / 工坊内容）先从列表拿掉，等 Steam 停下来；再卸载；
    /// 然后盯 Steam 的 installed 标记，最多 timeoutSec 秒。卸载失败（Steam 的失败回调）或超时 = false，不写记录。
    /// </summary>
    public static async Task<(bool Ok, string? Error)> Uninstall(uint appid, string name, long bytes, int timeoutSec = 90)
    {
        try
        {
            await Poll();
            string js = "(async()=>{const id=" + appid + ";const st=window.__clawDl||{};"
                + "const ov=(st.ov||{})['0'];const busy=()=>{const o=(st.ov||{})['0'];return !!(o&&o.update_appid==id&&!o.paused)};"
                + "const listed=(st.items&&st.items['0']||[]).some(i=>i.appid==id&&!i.completed);"
                + "if(busy()||listed){SteamClient.Downloads.RemoveFromDownloadList(id,'0');"
                + "for(let k=0;k<40&&busy();k++)await new Promise(r=>setTimeout(r,250));}"
                + "let failed=null;const h=SteamClient.Installs.RegisterForShowFailedUninstall?SteamClient.Installs.RegisterForShowFailedUninstall((a,e)=>{failed=String(e??'failed')}):null;"
                + "SteamClient.Installs.OpenUninstallWizard([id],'0',true);"
                + "const t0=Date.now();let ok=false;"
                + "while(Date.now()-t0<" + (timeoutSec * 1000) + "){await new Promise(r=>setTimeout(r,500));"
                + "const o=appStore.GetAppOverviewByAppID(id);if(!o||!o.installed){ok=true;break;}if(failed)break;}"
                + "try{h&&h.unregister()}catch(e){}"
                + "return JSON.stringify({ok,failed,stopped:busy()?false:true});})()";
            var r = await SteamCdp.Eval(js, (timeoutSec + 20) * 1000);
            var j = r is JsonValue v && v.TryGetValue(out string? text) ? JsonNode.Parse(text) : null;
            bool ok = (bool?)j?["ok"] ?? false;
            string? failed = (string?)j?["failed"];
            Log.Info($"steam uninstall {appid}: ok={ok} failed={failed ?? "-"}");
            if (ok) Append(new Record { AppId = appid, Name = name, Kind = "uninstall", Bytes = bytes, Time = DateTimeOffset.UtcNow.ToUnixTimeSeconds() });
            return (ok, ok ? null : failed != null ? "Steam 卸载失败" : "Steam 没有卸载，可能还在处理下载");
        }
        catch (Exception ex) { Log.Warn($"steam uninstall {appid}: {ex.Message}"); return (false, "Steam 没有响应"); }
    }

    // ---------------- 记录 ----------------

    private static string RecordPath => Path.Combine(App.CacheDir, "downloads.jsonl");
    private static List<Record>? _records;
    private static readonly HashSet<string> Seen = new();

    public static List<Record> Records()
    {
        if (_records != null) return _records;
        _records = new();
        try
        {
            if (File.Exists(RecordPath))
                foreach (var line in File.ReadLines(RecordPath))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var n = JsonNode.Parse(line)!;
                        var r = new Record { AppId = (uint)L(n["appid"]), Name = (string?)n["name"] ?? "", Kind = (string?)n["kind"] ?? "", Bytes = L(n["bytes"]), Time = L(n["time"]) };
                        _records.Add(r);
                        Seen.Add($"{r.AppId}|{r.Kind}|{r.Time}");
                    }
                    catch (Exception) { }
                }
        }
        catch (Exception ex) { Log.Warn($"downloads.jsonl: {ex.Message}"); }
        return _records;
    }

    private static void Append(Record r)
    {
        Records().Add(r);
        Seen.Add($"{r.AppId}|{r.Kind}|{r.Time}");
        try
        {
            var o = new JsonObject { ["appid"] = r.AppId, ["name"] = r.Name, ["kind"] = r.Kind, ["bytes"] = r.Bytes, ["time"] = r.Time };
            File.AppendAllText(RecordPath, o.ToJsonString() + "\n");
        }
        catch (Exception ex) { Log.Warn($"downloads.jsonl write: {ex.Message}"); }
    }

    /// <summary>Steam 列表里新完成的（有完成时间的）记进 downloads.jsonl。</summary>
    private static void Remember(Snapshot s)
    {
        Records();
        foreach (var i in s.Items)
        {
            if (!i.Completed || i.CompletedTime <= 0) continue;
            string kind = i.Install ? "install" : "update";
            if (Seen.Contains($"{i.AppId}|install|{i.CompletedTime}") || Seen.Contains($"{i.AppId}|update|{i.CompletedTime}")) continue;
            Append(new Record { AppId = i.AppId, Name = i.Name, Kind = kind, Bytes = i.Total, Time = i.CompletedTime });
        }
    }

    /// <summary>「清除」：清空记录，并把 Steam 列表里已完成的移掉。</summary>
    public static async Task ClearRecords(IEnumerable<uint> steamCompleted)
    {
        _records = new();
        try { File.WriteAllText(RecordPath, ""); } catch (Exception ex) { Log.Warn($"downloads.jsonl clear: {ex.Message}"); }
        foreach (var id in steamCompleted) await Remove(id);
    }

    private static readonly Dictionary<string, long> Logged = new();
    private static void LogOnce(string key, string msg)
    {
        long now = Environment.TickCount64;
        if (Logged.TryGetValue(key + msg, out var at) && now - at < 60_000) return;
        Logged[key + msg] = now;
        Log.Warn($"steam downloads {key}: {msg}");
    }
}
