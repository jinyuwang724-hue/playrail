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
        foreach (var pk in FindPackages(v)) {
            try { if (!PackageDisabled(pk)) Pm().SetPackageStatus(pk.Id.FullName, Windows.Management.Deployment.PackageStatus.Disabled); }
            catch (Exception e) { errors.Add(pk.Id.Name + " 停用不了：" + e.Message); }
        }
        MoveShortcuts(v, true, errors);
        TakeGameBarSlot(v, errors);
        HideGameBarWidgets(v, true, errors);
        // A watchdog that was mid-restart can leave one more behind.
        Thread.Sleep(400);
        KillAll(v);
    }

    static void Enable(Vendor v, List<string> errors) {
        foreach (var pk in FindPackages(v)) {
            try { if (PackageDisabled(pk)) Pm().ClearPackageStatus(pk.Id.FullName, Windows.Management.Deployment.PackageStatus.Disabled); }
            catch (Exception e) { errors.Add(pk.Id.Name + " 恢复不了：" + e.Message); }
        }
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
}
