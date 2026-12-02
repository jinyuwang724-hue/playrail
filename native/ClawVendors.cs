// ClawVendors.exe — turns the vendor software the toolbox replaces off and on again.
//
//   ClawVendors.exe state                      JSON array on stdout (works without admin)
//   ClawVendors.exe set <id> <off|on> <file>   needs admin (the agent starts it with "runas");
//                                              writes the new state of that app to <file>
//
// "Off" = scheduled tasks disabled and stopped, services set to Disabled and stopped, processes closed.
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
    }

    static readonly Vendor[] Vendors = {
        new Vendor { Id = "msi", Name = "MSI Center M", Services = new[] { "MSI Foundation Service" },
            Tasks = new[] { @"\MSI_Center_M_Server", @"\MSI_Center_M_Updater" },
            Paths = new[] { @"\WindowsApps\9426MICRO-STARINTERNATION.", @"\MSI\MSI Center M\" } },
        new Vendor { Id = "clawtweaks", Name = "ClawTweaks", Services = new string[0],
            Tasks = new[] { @"\ClawTweaks\ClawTweaksHelper" },
            Paths = new[] { @"\WindowsApps\MSIClaw.ClawTweaks", @"\ClawTweaksCenter\" } },
        new Vendor { Id = "intel-dsa", Name = "Intel 驱动与支持助手", Services = new[] { "DSAService", "DSAUpdateService" },
            Tasks = new string[0], Paths = new[] { @"\Intel\Driver and Support Assistant\" } },
        new Vendor { Id = "winhanced", Name = "Winhanced", Services = new string[0],
            // The watchdog restarts the others: it goes first.
            Tasks = new[] { @"\WinhancedWatchdog", @"\WinhancedRuntimeRepair", @"\WinhancedWHServiceHost",
                            @"\WinhancedUserSessionHost", @"\WinhancedUiBridge" },
            Paths = new[] { @"\Program Files\Winhanced\", @"\WindowsApps\WinhancedHUD_", @"\WindowsApps\Winhanced_" },
            // The tasks bring back the service, watchdog and HUD; the app window itself is started by the user.
            Apps = new[] { @"%ProgramFiles%\Winhanced\Winhanced.exe" } },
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
        int count;
        running.TryGetValue(v.Id, out count);
        // A process alone (e.g. a Game Bar widget Windows itself starts) does not make an app "on":
        // the switch is about what starts it. "running" is reported separately.
        return new Dictionary<string, object> {
            { "id", v.Id }, { "name", v.Name }, { "installed", installed || count > 0 },
            { "services", services }, { "tasks", tasks }, { "running", count },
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
        // A watchdog that was mid-restart can leave one more behind.
        Thread.Sleep(400);
        KillAll(v);
    }

    static void Enable(Vendor v, List<string> errors) {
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
}
