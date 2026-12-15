// ClawVendors.exe — turns the vendor software the toolbox replaces off and on again.
//
//   ClawVendors.exe state                      JSON array on stdout (works without admin)
//   ClawVendors.exe set <id> <off|on> <file>   needs admin (the agent starts it with "runas");
//                                              writes the new state of that app to <file>
//
// "Off" = scheduled tasks disabled and stopped, services set to Disabled and stopped, processes closed,
// their MSIX packages (apps, Game Bar widgets) set to PackageStatus.Disabled, Start menu shortcuts moved
// into %ProgramData%\ClawToolbox\vendor-hidden, and Game Bar's OEM first slot handed to the toolbox widget.
// Nothing is uninstalled. "On" puts tasks back on, services back to automatic, and starts what
// normally starts at logon. Everything goes through APIs (SCM, Task Scheduler COM, process handles),
// never sc.exe / schtasks.exe, so a switch takes well under a second.
// Compiled with the .NET Framework csc (C# 5): no string interpolation, no ?. operators.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

static class ClawVendors {
    sealed class Vendor {
        public string Id, Name;
        public string[] Services, Tasks, Paths;
        public string[] Apps = new string[0];  // started again (as the user, through Explorer) when switched back on
        // 12-15 jinyu：禁用 = 从机器上「消失」但留在本地，解除后原样回来
        public string[] Packages = new string[0];   // MSIX package names: disabled with PackageManager.SetPackageStatus
        public string[] Shortcuts = new string[0];  // Start menu shortcuts (relative to ...\Start Menu\Programs), moved aside
    }

    static readonly Vendor[] Vendors = {
        new Vendor { Id = "msi", Name = "MSI Center M", Services = new[] { "MSI Foundation Service" },
            Tasks = new[] { @"\MSI_Center_M_Server", @"\MSI_Center_M_Updater" },
            Paths = new[] { @"\WindowsApps\9426MICRO-STARINTERNATION.", @"\MSI\MSI Center M\" },
            // MSI Center M itself and MSI Quick Settings (its Game Bar widget, which also takes Game Bar's OEM first slot)
            Packages = new[] { "9426MICRO-STARINTERNATION.64797CC12EF8E", "9426MICRO-STARINTERNATION.MSIQuickSettings" } },
        new Vendor { Id = "clawtweaks", Name = "ClawTweaks", Services = new string[0],
            Tasks = new[] { @"\ClawTweaks\ClawTweaksHelper" },
            Paths = new[] { @"\WindowsApps\MSIClaw.ClawTweaks", @"\ClawTweaksCenter\" },
            Packages = new[] { "MSIClaw.ClawTweaks" } },
        new Vendor { Id = "intel-dsa", Name = "Intel 驱动与支持助手", Services = new[] { "DSAService", "DSAUpdateService" },
            Tasks = new string[0], Paths = new[] { @"\Intel\Driver and Support Assistant\" },
            Shortcuts = new[] { "Intel Driver & Support Assistant.lnk" } },
        new Vendor { Id = "winhanced", Name = "Winhanced", Services = new string[0],
            // The watchdog restarts the others: it goes first.
            Tasks = new[] { @"\WinhancedWatchdog", @"\WinhancedRuntimeRepair", @"\WinhancedWHServiceHost",
                            @"\WinhancedUserSessionHost", @"\WinhancedUiBridge" },
            Paths = new[] { @"\Program Files\Winhanced\", @"\WindowsApps\WinhancedHUD_", @"\WindowsApps\Winhanced_" },
            // The tasks bring back the service, watchdog and HUD; the app window itself is started by the user.
            Apps = new[] { @"%ProgramFiles%\Winhanced\Winhanced.exe" },
            Packages = new[] { "WinhancedHUD", "Winhanced" },
            Shortcuts = new[] { "Winhanced.lnk" } },
    };

    static int Main(string[] args) {
        try {
            if (args.Length == 1 && args[0] == "state") {
                var list = new List<object>();
                var running = RunningCounts();
                foreach (var v in Vendors) list.Add(State(v, running));
                byte[] json = new UTF8Encoding(false).GetBytes(new JavaScriptSerializer().Serialize(list));
                using (var o = Console.OpenStandardOutput()) o.Write(json, 0, json.Length);
                return 0;
            }
            if (args.Length == 4 && args[0] == "set" && (args[2] == "off" || args[2] == "on")) {
                Vendor v = null;
                foreach (var x in Vendors) if (x.Id == args[1]) v = x;
                var result = new Dictionary<string, object>();
                var errors = new List<string>();
                if (v == null) errors.Add("不认识的软件");
                else if (args[2] == "off") Disable(v, errors);
                else Enable(v, errors);
                if (v != null) result["app"] = State(v, RunningCounts());
                result["errors"] = errors;
                File.WriteAllText(args[3], new JavaScriptSerializer().Serialize(result), new UTF8Encoding(false));
                return errors.Count == 0 ? 0 : 2;
            }
            Console.Error.WriteLine("usage: ClawVendors state | set <id> <off|on> <file>");
            return 1;
        } catch (Exception e) {
            Console.Error.WriteLine(e.Message);
            return 3;
        }
    }

    // ---------------- state ----------------

    static Dictionary<string, object> State(Vendor v, Dictionary<string, int> running) {
        bool installed = false, allOff = true;
        var services = new List<object>();
        foreach (string s in v.Services) {
            int start = ServiceStart(s);
            if (start < 0) continue;
            installed = true;
            allOff &= start == 4;
            services.Add(new Dictionary<string, object> { { "name", s }, { "disabled", start == 4 } });
        }
        var tasks = new List<object>();
        object scheduler = Scheduler();
        foreach (string t in v.Tasks) {
            dynamic task = FindTask(scheduler, t);
            if (task == null) continue;
            installed = true;
            bool enabled = true;
            try { enabled = task.Enabled; } catch (Exception) { }
            allOff &= !enabled;
            tasks.Add(new Dictionary<string, object> { { "name", t }, { "enabled", enabled } });
        }
        var packages = new List<object>();
        foreach (var pk in FindPackages(v)) {
            installed = true;
            bool off = PackageDisabled(pk);
            allOff &= off;
            packages.Add(new Dictionary<string, object> { { "name", pk.Id.Name }, { "disabled", off } });
        }
        foreach (var h in ReadHidden(v)) {
            installed = true;
            packages.Add(new Dictionary<string, object> { { "name", h["name"] }, { "disabled", true }, { "hidden", true } });
        }
        int count;
        running.TryGetValue(v.Id, out count);
        // A process alone (e.g. a Game Bar widget Windows itself starts) does not make an app "on":
        // the switch is about what starts it. "running" is reported separately.
        return new Dictionary<string, object> {
            { "id", v.Id }, { "name", v.Name }, { "installed", installed || count > 0 },
            { "services", services }, { "tasks", tasks }, { "packages", packages }, { "running", count },
            { "disabled", installed && allOff },
        };
    }

    static int ServiceStart(string name) {
        using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name)) {
            if (key == null || key.GetValue("ImagePath") == null) return -1;
            object start = key.GetValue("Start");
            return start is int ? (int)start : 3;
        }
    }

    static object Scheduler() {
        try {
            dynamic s = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
            s.Connect();
            return s;
        } catch (Exception) { return null; }
    }

    static object FindTask(object scheduler, string path) {
        if (scheduler == null) return null;
        int cut = path.LastIndexOf('\\');
        string folder = cut <= 0 ? "\\" : path.Substring(0, cut), name = path.Substring(cut + 1);
        try {
            dynamic s = scheduler;
            dynamic f = s.GetFolder(folder);
            return f.GetTask(name);
        } catch (Exception) { return null; }
    }

    // ---------------- processes ----------------

    const int QueryLimited = 0x1000, Terminate = 0x0001;
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr h, uint code);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);

    static string ImagePath(int pid) {
        IntPtr h = OpenProcess(QueryLimited, false, pid);
        if (h == IntPtr.Zero) return null;
        try {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        } finally { CloseHandle(h); }
    }

    static bool Owns(Vendor v, string path) {
        if (path == null) return false;
        foreach (string part in v.Paths) if (path.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    static Dictionary<string, int> RunningCounts() {
        var counts = new Dictionary<string, int>();
        foreach (var p in Process.GetProcesses()) {
            string path = ImagePath(p.Id);
            foreach (var v in Vendors) if (Owns(v, path)) { int c; counts.TryGetValue(v.Id, out c); counts[v.Id] = c + 1; }
            p.Dispose();
        }
        return counts;
    }

    static int KillAll(Vendor v) {
        int killed = 0;
        int self = Process.GetCurrentProcess().Id;
        foreach (var p in Process.GetProcesses()) {
            if (p.Id != self && Owns(v, ImagePath(p.Id))) {
                IntPtr h = OpenProcess(Terminate, false, p.Id);
                if (h != IntPtr.Zero) { if (TerminateProcess(h, 1)) killed++; CloseHandle(h); }
            }
            p.Dispose();
        }
        return killed;
    }

    // ---------------- services ----------------

    const uint ScManagerAll = 0xF003F, ServiceChangeConfig = 0x0002, NoChange = 0xFFFFFFFF;
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr OpenSCManager(string machine, string db, uint access);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr OpenService(IntPtr scm, string name, uint access);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool ChangeServiceConfig(IntPtr svc, uint type, uint start, uint error, string path, string group, IntPtr tag, string deps, string user, string pass, string display);
    [DllImport("advapi32.dll")] static extern bool CloseServiceHandle(IntPtr h);

    static void SetStart(string name, uint start, List<string> errors) {
        IntPtr scm = OpenSCManager(null, null, ScManagerAll);
        if (scm == IntPtr.Zero) { errors.Add("服务管理器打不开：" + Marshal.GetLastWin32Error()); return; }
        try {
            IntPtr svc = OpenService(scm, name, ServiceChangeConfig);
            if (svc == IntPtr.Zero) { errors.Add(name + " 打不开：" + Marshal.GetLastWin32Error()); return; }
            try {
                if (!ChangeServiceConfig(svc, NoChange, start, NoChange, null, null, IntPtr.Zero, null, null, null, null))
                    errors.Add(name + " 改不了启动方式：" + Marshal.GetLastWin32Error());
            } finally { CloseServiceHandle(svc); }
        } finally { CloseServiceHandle(scm); }
    }

    static void StopService(string name) {
        try {
            using (var sc = new System.ServiceProcess.ServiceController(name)) {
                if (sc.Status != System.ServiceProcess.ServiceControllerStatus.Stopped &&
                    sc.Status != System.ServiceProcess.ServiceControllerStatus.StopPending) sc.Stop();
            }
        } catch (Exception) { }  // processes are closed after this anyway
    }

    static void StartService(string name, List<string> errors) {
        try {
            using (var sc = new System.ServiceProcess.ServiceController(name)) {
                if (sc.Status == System.ServiceProcess.ServiceControllerStatus.Stopped) sc.Start();
            }
        } catch (Exception e) { errors.Add(name + " 没能启动：" + e.Message); }
    }

    // ---------------- switching ----------------

    static void Disable(Vendor v, List<string> errors) {
        object scheduler = Scheduler();
        // First take away everything that could start it again, then close what runs.
        foreach (string t in v.Tasks) {
            dynamic task = FindTask(scheduler, t);
            if (task == null) continue;
            try { task.Enabled = false; } catch (Exception e) { errors.Add(t + " 关不掉：" + e.Message); }
            try { task.Stop(0); } catch (Exception) { }
        }
        foreach (string s in v.Services) if (ServiceStart(s) >= 0) { SetStart(s, 4, errors); StopService(s); }
        KillAll(v);
        // Disabling a package also ends its processes and blocks new launches (Game Bar widget, Start tile).
        HidePackages(v, errors);
        MoveShortcuts(v, true, errors);
        TakeGameBarSlot(v, errors);
        HideGameBarWidgets(v, true, errors);
        // A watchdog that was mid-restart can leave one more behind.
        Thread.Sleep(400);
        KillAll(v);
    }

    static void Enable(Vendor v, List<string> errors) {
        ShowPackages(v, errors);
        MoveShortcuts(v, false, errors);
        GiveBackGameBarSlot(v, errors);
        HideGameBarWidgets(v, false, errors);
        object scheduler = Scheduler();
        foreach (string s in v.Services) if (ServiceStart(s) >= 0) { SetStart(s, 2, errors); StartService(s, errors); }
        foreach (string t in v.Tasks) {
            dynamic task = FindTask(scheduler, t);
            if (task == null) continue;
            try { task.Enabled = true; } catch (Exception e) { errors.Add(t + " 开不了：" + e.Message); continue; }
            // What normally starts at logon / boot starts now, so "on" means running again without a restart.
            try {
                bool atStart = false;
                foreach (dynamic trigger in task.Definition.Triggers) { int type = trigger.Type; if (type == 8 || type == 9) atStart = true; }
                int state = task.State;
                if (atStart && state != 4) task.Run(null);
            } catch (Exception) { }
        }
        if (v.Apps.Length == 0) return;
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses()) { string path = ImagePath(p.Id); if (path != null) running.Add(path); p.Dispose(); }
        foreach (string app in v.Apps) {
            string path = Environment.ExpandEnvironmentVariables(app);
            if (!File.Exists(path) || running.Contains(path)) continue;
            // Through Explorer, so it runs as the user and not with this process's admin rights.
            try { Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + path + "\"").Dispose(); }
            catch (Exception e) { errors.Add(Path.GetFileName(path) + " 没能打开：" + e.Message); }
        }
    }
    // ---------------- packages, shortcuts, Game Bar slot ----------------

    static Windows.Management.Deployment.PackageManager _pm;
    static Windows.Management.Deployment.PackageManager Pm() { if (_pm == null) _pm = new Windows.Management.Deployment.PackageManager(); return _pm; }

    static List<Windows.ApplicationModel.Package> FindPackages(Vendor v) {
        var found = new List<Windows.ApplicationModel.Package>();
        if (v.Packages.Length == 0) return found;
        try {
            foreach (var pk in Pm().FindPackagesForUser("")) {
                string name = pk.Id.Name;
                foreach (string want in v.Packages) if (string.Equals(name, want, StringComparison.OrdinalIgnoreCase)) found.Add(pk);
            }
        } catch (Exception) { }
        return found;
    }

    static bool PackageDisabled(Windows.ApplicationModel.Package pk) {
        try { return pk.Status.Disabled; } catch (Exception) { return false; }
    }

    static string HiddenRoot { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ClawToolbox", "vendor-hidden"); } }

    static void MoveShortcuts(Vendor v, bool hide, List<string> errors) {
        string[] menus = {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
        };
        for (int m = 0; m < menus.Length; m++) {
            foreach (string rel in v.Shortcuts) {
                string live = Path.Combine(menus[m], rel), kept = Path.Combine(HiddenRoot, v.Id, m == 0 ? "common" : "user", rel);
                string from = hide ? live : kept, to = hide ? kept : live;
                if (!File.Exists(from)) continue;
                try {
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    if (File.Exists(to)) File.Delete(to);
                    File.Move(from, to);
                } catch (Exception e) { errors.Add(Path.GetFileNameWithoutExtension(rel) + " 的开始菜单图标没挪动：" + e.Message); }
            }
        }
    }

    const string SlotKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\GamingConfiguration", SlotValue = "OEMGameBarWidget";
    const string OurWidget = "ClawToolbox.GameBarWidget_ba3r68zr466za";

    static string SlotFile(Vendor v) { return Path.Combine(HiddenRoot, v.Id, "gamebar-slot.txt"); }

    /// <summary>Game Bar 第一格（OEM 小组件）是这家的：记下来，换成工具箱的小组件（装了的话）。</summary>
    static void TakeGameBarSlot(Vendor v, List<string> errors) {
        try {
            using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(SlotKey, true)) {
                if (key == null) return;
                string cur = key.GetValue(SlotValue) as string;
                if (string.IsNullOrEmpty(cur)) return;
                bool theirs = false;
                foreach (string pk in v.Packages) if (cur.StartsWith(pk + "_", StringComparison.OrdinalIgnoreCase)) theirs = true;
                if (!theirs) return;
                Directory.CreateDirectory(Path.GetDirectoryName(SlotFile(v)));
                File.WriteAllText(SlotFile(v), cur, new UTF8Encoding(false));
                bool ours = false;
                try { foreach (var pk in Pm().FindPackagesForUser("")) if (pk.Id.FamilyName == OurWidget) ours = true; } catch (Exception) { }
                if (ours) key.SetValue(SlotValue, OurWidget);
                else key.DeleteValue(SlotValue, false);
            }
        } catch (Exception e) { errors.Add("Game Bar 第一格没换过来：" + e.Message); }
    }

    /// <summary>解除禁用：第一格还是禁用时换上的（工具箱或空着），就还给原来那家。</summary>
    static void GiveBackGameBarSlot(Vendor v, List<string> errors) {
        string file = SlotFile(v);
        if (!File.Exists(file)) return;
        try {
            string old = File.ReadAllText(file).Trim();
            using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(SlotKey, true)) {
                if (key == null) return;
                string cur = key.GetValue(SlotValue) as string;
                if (old.Length > 0 && (string.IsNullOrEmpty(cur) || cur == OurWidget)) key.SetValue(SlotValue, old);
            }
            File.Delete(file);
        } catch (Exception e) { errors.Add("Game Bar 第一格没还回去：" + e.Message); }
    }
    // Game Bar 照样列出停用了的包的小组件（只是打不开）。它自己的「在小组件菜单中显示」和收藏存在
    // profileDataSettings.txt 的 settingsStorage["widget_<包家族名>_<应用>_<小组件>"] 里：
    // homeMenuVisibleUser / isFavorite。禁用时都改成 false（原值记在 vendor-hidden\<id>\gamebar-widgets.json），解除时还原。
    // Game Bar 开着会用内存里的设置把文件写回去，所以先把它关掉（下次 Win+G 会重新打开）。
    static string GameBarProfile { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Packages", "Microsoft.XboxGamingOverlay_8wekyb3d8bbwe", "LocalState", "profileDataSettings.txt"); } }
    static readonly string[] WidgetFlags = { "homeMenuVisibleUser", "isFavorite" };

    static void HideGameBarWidgets(Vendor v, bool hide, List<string> errors) {
        if (v.Packages.Length == 0 || !File.Exists(GameBarProfile)) return;
        string memo = Path.Combine(HiddenRoot, v.Id, "gamebar-widgets.json");
        if (!hide && !File.Exists(memo)) return;
        try {
            var json = new JavaScriptSerializer();
            var families = new List<string>();
            foreach (var pk in FindPackages(v)) families.Add(pk.Id.FamilyName);
            foreach (var p in Process.GetProcessesByName("GameBar")) { try { p.Kill(); p.WaitForExit(3000); } catch (Exception) { } p.Dispose(); }
            var root = json.DeserializeObject(File.ReadAllText(GameBarProfile)) as Dictionary<string, object>;
            var profile = root == null ? null : root["profile"] as Dictionary<string, object>;
            object st;
            if (profile == null || !profile.TryGetValue("settingsStorage", out st) || !(st is Dictionary<string, object>)) return;
            var storage = (Dictionary<string, object>)st;
            if (hide) {
                var old = new Dictionary<string, object>();
                foreach (string key in new List<string>(storage.Keys)) {
                    bool theirs = false;
                    foreach (string f in families) if (key.StartsWith("widget_" + f + "_", StringComparison.OrdinalIgnoreCase)) theirs = true;
                    var w = storage[key] as Dictionary<string, object>;
                    if (!theirs || w == null) continue;
                    var was = new Dictionary<string, object>();
                    foreach (string flag in WidgetFlags) { object x; was[flag] = w.TryGetValue(flag, out x) ? x : null; w[flag] = false; }
                    old[key] = was;
                }
                if (old.Count == 0) return;
                // 已经藏过一次（重复禁用）就别用藏后的 false 覆盖原值
                if (!File.Exists(memo)) {
                    Directory.CreateDirectory(Path.GetDirectoryName(memo));
                    File.WriteAllText(memo, json.Serialize(old), new UTF8Encoding(false));
                }
            } else {
                var old = json.DeserializeObject(File.ReadAllText(memo)) as Dictionary<string, object>;
                if (old != null)
                    foreach (var kv in old) {
                        object wo; var was = kv.Value as Dictionary<string, object>;
                        if (was == null || !storage.TryGetValue(kv.Key, out wo) || !(wo is Dictionary<string, object>)) continue;
                        var w = (Dictionary<string, object>)wo;
                        foreach (string flag in WidgetFlags) {
                            object x;
                            if (was.TryGetValue(flag, out x) && x != null) w[flag] = x; else w.Remove(flag);
                        }
                    }
                File.Delete(memo);
            }
            File.WriteAllText(GameBarProfile, json.Serialize(root), new UTF8Encoding(false));
        } catch (Exception e) { errors.Add("Game Bar 里的小组件没藏好：" + e.Message); }
    }
    // ---------------- packages: hide (unregister, keep staged) / show (register again) ----------------
    // 12-15：PackageStatus.Disabled 只让它打不开，Game Bar 照样列出小组件。所以禁用 =
    //   预置给所有用户（安装文件就一直留在 WindowsApps，叫「已暂存」）→ 备份应用数据 → 从当前用户注销。
    // 解除 = 按原来的安装目录重新登记（Add-AppxPackage -Register …\AppxManifest.xml -DisableDevelopmentMode）
    //   → 放回应用数据 → 原来没预置的撤掉预置。记录在 vendor-hidden\<id>\packages.json。
    // 注销 / 登记走 PowerShell 的 Appx 命令：PackageManager.RemovePackageAsync 在这里回报成功却没注销（12-15 实测）。

    static string HiddenFile(Vendor v) { return Path.Combine(HiddenRoot, v.Id, "packages.json"); }

    static List<Dictionary<string, object>> ReadHidden(Vendor v) {
        var list = new List<Dictionary<string, object>>();
        try {
            if (!File.Exists(HiddenFile(v))) return list;
            var arr = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(HiddenFile(v))) as object[];
            if (arr != null) foreach (object o in arr) { var d = o as Dictionary<string, object>; if (d != null) list.Add(d); }
        } catch (Exception) { }
        return list;
    }

    static void WriteHidden(Vendor v, List<Dictionary<string, object>> list) {
        string file = HiddenFile(v);
        if (list.Count == 0) { if (File.Exists(file)) File.Delete(file); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.WriteAllText(file, new JavaScriptSerializer().Serialize(list), new UTF8Encoding(false));
    }

    static string Ps(string script) {
        var info = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"$ErrorActionPreference='Stop'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; " + script.Replace("\"", "\\\"") + "\"") {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
            StandardErrorEncoding = Encoding.UTF8, StandardOutputEncoding = Encoding.UTF8,
        };
        using (var proc = Process.Start(info)) {
            string err = proc.StandardError.ReadToEnd();
            proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(60000);
            return proc.ExitCode == 0 ? null : (err.Trim().Length > 0 ? err.Trim().Split('\n')[0].Trim() : "exit " + proc.ExitCode);
        }
    }

    static bool Provisioned(string family) {
        try { foreach (var pk in Pm().FindProvisionedPackages()) if (pk.Id.FamilyName == family) return true; } catch (Exception) { }
        return false;
    }

    static string AppData(string family) {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", family);
    }

    /// <summary>删目录：先把只读 / 隐藏 / 系统属性去掉（应用数据里的注册表日志是隐藏 + 系统），删不掉的跳过。</summary>
    static void DeleteDir(string dir) {
        if (!Directory.Exists(dir)) return;
        try {
            foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) { try { File.SetAttributes(f, FileAttributes.Normal); } catch (Exception) { } }
            foreach (string d in Directory.GetDirectories(dir, "*", SearchOption.AllDirectories)) { try { new DirectoryInfo(d).Attributes = FileAttributes.Directory; } catch (Exception) { } }
            Directory.Delete(dir, true);
        } catch (Exception) { }
    }

    /// <summary>稀疏包（身份包）：外部程序目录 + 装它用的 msix。外部目录优先问系统，问不到就从清单里的可执行文件路径找不到时放弃。</summary>
    static string SparseExternal(Windows.ApplicationModel.Package pk) {
        try { var p = pk.EffectiveExternalPath; if (!string.IsNullOrEmpty(p) && Directory.Exists(p)) return p; } catch (Exception) { }
        return null;
    }

    static string SparseMsix(string external, string name) {
        try {
            var all = new List<string>(Directory.GetFiles(external, "*.msix", SearchOption.TopDirectoryOnly));
            if (all.Count == 0) all.AddRange(Directory.GetFiles(external, "*.msix", SearchOption.AllDirectories));
            foreach (string f in all) if (Path.GetFileName(f).StartsWith(name + ".", StringComparison.OrdinalIgnoreCase)) return f;
            if (all.Count == 1) return all[0];
        } catch (Exception) { }
        return null;
    }

    static void CopyDir(string from, string to) {
        Directory.CreateDirectory(to);
        foreach (string f in Directory.GetFiles(from)) { try { File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true); } catch (Exception) { } }
        foreach (string d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
    }

    static void HidePackages(Vendor v, List<string> errors) {
        var hidden = ReadHidden(v);
        foreach (var pk in FindPackages(v)) {
            string name = pk.Id.Name, family = pk.Id.FamilyName, full = pk.Id.FullName, location;
            try { location = pk.InstalledLocation.Path; } catch (Exception) { location = null; }
            if (location == null) { errors.Add(name + " 找不到安装目录，没有藏"); continue; }
            // 稀疏包（身份包，程序在外部目录，如 Winhanced.Identity.msix）注销后 WindowsApps 里什么都不留、要原 msix 才装得回：
            // 12-16 起把 msix 存一份到 vendor-hidden，记下外部目录，再注销；恢复时用存的 msix + 外部目录装回去。
            // 找不到外部目录或 msix 就退回只停用（至少打不开）
            bool sparse = false;
            try { sparse = File.ReadAllText(Path.Combine(location, "AppxManifest.xml")).IndexOf("AllowExternalContent", StringComparison.OrdinalIgnoreCase) >= 0; } catch (Exception) { sparse = true; }
            if (sparse) {
                string ext = SparseExternal(pk), msix = ext == null ? null : SparseMsix(ext, name);
                if (msix == null) {
                    try { if (!PackageDisabled(pk)) Pm().SetPackageStatus(full, Windows.Management.Deployment.PackageStatus.Disabled); }
                    catch (Exception e) { errors.Add(name + " 停用不了：" + e.Message); }
                    continue;
                }
                try {
                    string keep = Path.Combine(HiddenRoot, v.Id, "sparse", Path.GetFileName(msix));
                    Directory.CreateDirectory(Path.GetDirectoryName(keep));
                    File.Copy(msix, keep, true);
                    string data = AppData(family), dest = Path.Combine(HiddenRoot, v.Id, "appdata", family);
                    DeleteDir(dest);
                    if (Directory.Exists(data)) CopyDir(data, dest);
                    // 停用标记先清掉：带着它注销，装回来时还是停用的
                    try { if (PackageDisabled(pk)) Pm().ClearPackageStatus(full, Windows.Management.Deployment.PackageStatus.Disabled); } catch (Exception) { }
                    hidden.RemoveAll(h => (h["family"] as string) == family);
                    hidden.Add(new Dictionary<string, object> { { "name", name }, { "family", family }, { "fullName", full },
                        { "location", location }, { "sparse", true }, { "msix", keep }, { "external", ext } });
                    WriteHidden(v, hidden);
                    string err = Ps("Remove-AppxPackage -Package '" + full + "'");
                    if (err != null) throw new Exception(err);
                } catch (Exception e) {
                    errors.Add(name + " 没藏起来：" + e.Message);
                    try { Pm().SetPackageStatus(full, Windows.Management.Deployment.PackageStatus.Disabled); } catch (Exception) { }
                }
                continue;
            }
            bool wasProvisioned = Provisioned(family);
            try {
                if (!wasProvisioned) {
                    var op = Pm().ProvisionPackageForAllUsersAsync(family);
                    while (op.Status == Windows.Foundation.AsyncStatus.Started) Thread.Sleep(50);
                    if (op.Status != Windows.Foundation.AsyncStatus.Completed) throw new Exception("预置失败（" + op.Status + "）");
                    var res = op.GetResults();
                    if (res.ExtendedErrorCode != null) throw new Exception("预置失败：" + res.ErrorText);
                    if (!Provisioned(family)) throw new Exception("预置后查不到");
                }
                // 应用数据跟着用户注销会被删掉：先拷出来
                string data = AppData(family), dest = Path.Combine(HiddenRoot, v.Id, "appdata", family);
                DeleteDir(dest);
                if (Directory.Exists(data)) CopyDir(data, dest);
                hidden.RemoveAll(h => (h["family"] as string) == family);
                hidden.Add(new Dictionary<string, object> { { "name", name }, { "family", family }, { "fullName", full },
                    { "location", location }, { "provisionedBefore", wasProvisioned } });
                WriteHidden(v, hidden);
                string err = Ps("Remove-AppxPackage -Package '" + full + "'");
                if (err != null) throw new Exception(err);
                if (!File.Exists(Path.Combine(location, "AppxManifest.xml"))) errors.Add(name + " 注销后安装文件不见了");
            } catch (Exception e) {
                errors.Add(name + " 没藏起来：" + e.Message);
                // 至少让它打不开
                try { Pm().SetPackageStatus(full, Windows.Management.Deployment.PackageStatus.Disabled); } catch (Exception) { }
            }
        }
    }

    static void ShowPackages(Vendor v, List<string> errors) {
        var hidden = ReadHidden(v);
        foreach (var h in hidden.ToArray()) {
            string name = h["name"] as string, family = h["family"] as string, location = h["location"] as string;
            bool isSparse = h.ContainsKey("sparse") && h["sparse"] is bool && (bool)h["sparse"];
            try {
                string err = isSparse
                    ? Ps("Add-AppxPackage -Path '" + (h["msix"] as string) + "' -ExternalLocation '" + (h["external"] as string) + "'")
                    : Ps("Add-AppxPackage -Register '" + Path.Combine(location, "AppxManifest.xml") + "' -DisableDevelopmentMode");
                if (err != null) throw new Exception(err);
                string kept = Path.Combine(HiddenRoot, v.Id, "appdata", family);
                if (Directory.Exists(kept)) { CopyDir(kept, AppData(family)); DeleteDir(kept); }
                if (isSparse) { try { File.Delete(h["msix"] as string); } catch (Exception) { } }
                if (!isSparse && !(h.ContainsKey("provisionedBefore") && h["provisionedBefore"] is bool && (bool)h["provisionedBefore"])) {
                    var op = Pm().DeprovisionPackageForAllUsersAsync(family);
                    while (op.Status == Windows.Foundation.AsyncStatus.Started) Thread.Sleep(50);
                }
                hidden.Remove(h);
            } catch (Exception e) { errors.Add(name + " 没恢复：" + e.Message); }
        }
        WriteHidden(v, hidden);
        // 早先（只停用、没注销时）留下的停用标记
        foreach (var pk in FindPackages(v)) {
            try { if (PackageDisabled(pk)) Pm().ClearPackageStatus(pk.Id.FullName, Windows.Management.Deployment.PackageStatus.Disabled); }
            catch (Exception e) { errors.Add(pk.Id.Name + " 恢复不了：" + e.Message); }
        }
    }
}
