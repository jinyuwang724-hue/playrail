using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;

// Intel driver installers for the 系统 page's update list (12-13). The agent downloads the installer
// from downloadmirror.intel.com without rights and starts this program elevated:
//   ClawSignedInstall.exe <result file> <installer> <sha1> [--dry] [installer switches...]
//   ClawSignedInstall.exe <result file> <driver.zip> <sha256> [--dry]   (MSI China driver package → PnPUtil, 12-14)
// It copies the installer into %ProgramData%\ClawToolbox\Updates\intel (only administrators can write
// there), checks the SHA1 from Intel's catalogue and that the file carries a valid Authenticode signature
// from Intel Corporation, then runs it with the switches and returns its exit code.
// Errors go to the result file (one line) and exit code 90001.
static class ClawSignedInstall {
    const int Failed = 90001;

    static int Main(string[] args) {
        if (args.Length < 3) return Failed;
        string result = args[0];
        try {
            string source = args[1], sha1 = args[2];
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ClawToolbox", "Updates");
            if (sha1.Length == 64) return DriverZip(result, source, sha1, args.Length > 3 && args[3] == "--dry", root);
            int at = 3;
            bool dry = args.Length > at && args[at] == "--dry";
            if (dry) at++;
            string switches = string.Join(" ", args, at, args.Length - at);
            if (switches.IndexOfAny(new[] { '&', '|', '>', '<', '^', '"' }) >= 0) throw new ArgumentException("安装参数不对");
            if (sha1.Length != 40) throw new ArgumentException("缺少 SHA1");
            string name = Path.GetFileName(source);
            if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("只运行 .exe 安装程序");
            string dir = Path.Combine(root, "intel");
            Prepare(root, dir);
            string file = Path.Combine(dir, name);
            File.Copy(source, file, true);
            if (!Hash(file).Equals(sha1, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("SHA1 校验不对，已丢弃");
            CheckSignature(file);
            if (dry) { File.Delete(file); Write(result, "ok"); return 0; }
            int code = RunWatched(new ProcessStartInfo(file, switches) { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true });
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            Write(result, "exit " + code);
            return code;
        } catch (Exception e) {
            Write(result, e.Message);
            return Failed;
        }
    }

    // ---- 进程树 + 向导窗口 ----
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcEntry {
        public uint dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID; public int pcPriClassBase; public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snap, ref ProcEntry e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr snap, ref ProcEntry e);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr w, EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);

    static HashSet<uint> Tree(int root) {
        var parent = new Dictionary<uint, uint>();
        IntPtr snap = CreateToolhelp32Snapshot(2 /* TH32CS_SNAPPROCESS */, 0);
        var set = new HashSet<uint> { (uint)root };
        if (snap == (IntPtr)(-1)) return set;
        try {
            var e = new ProcEntry { dwSize = (uint)Marshal.SizeOf(typeof(ProcEntry)) };
            for (bool ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e)) parent[e.th32ProcessID] = e.th32ParentProcessID;
        } finally { CloseHandle(snap); }
        for (bool grew = true; grew; ) {
            grew = false;
            foreach (var kv in parent) if (!set.Contains(kv.Key) && set.Contains(kv.Value)) { set.Add(kv.Key); grew = true; }
        }
        return set;
    }

    // 带按钮的可见顶层窗口 = 向导 / 提示框
    static bool HasWizard(int root) {
        var tree = Tree(root);
        bool found = false;
        EnumWindows((h, l) => {
            uint pid; GetWindowThreadProcessId(h, out pid);
            if (!tree.Contains(pid) || !IsWindowVisible(h)) return true;
            EnumChildWindows(h, (c, ll) => {
                var cls = new StringBuilder(64); GetClassName(c, cls, 64);
                if (IsWindowVisible(c) && cls.ToString() == "Button") { found = true; return false; }
                return true;
            }, IntPtr.Zero);
            return !found;
        }, IntPtr.Zero);
        return found;
    }

    static void KillTree(int root) {
        foreach (var id in Tree(root)) {
            try { using (var q = Process.GetProcessById((int)id)) q.Kill(); } catch (Exception) { }
        }
    }

    static int RunWatched(ProcessStartInfo start) {
        using (var p = Process.Start(start)) {
            // 12-14：蓝牙安装用错参数弹出了向导，用户看不到也点不了（窗口是管理员的），一直卡着。
            // 静默安装不该有带按钮的窗口：这样的窗口停留 20 秒就停掉整棵进程树；总时长 30 分钟封顶
            var watch = Stopwatch.StartNew();
            long wizardSince = -1;
            while (!p.WaitForExit(2000)) {
                if (watch.Elapsed.TotalMinutes > 30) { KillTree(p.Id); throw new TimeoutException("安装程序 30 分钟还没结束，已停止"); }
                if (HasWizard(p.Id)) {
                    if (wizardSince < 0) wizardSince = watch.ElapsedMilliseconds;
                    else if (watch.ElapsedMilliseconds - wizardSince > 20000) { KillTree(p.Id); throw new InvalidOperationException("安装程序弹出了向导，没能静默安装，已停止"); }
                } else wizardSince = -1;
            }
            return p.ExitCode;
        }
    }

    // 12-14：微星中国区的驱动包（.zip，官方目录给 SHA256）：拷进只有管理员能写的目录、核对 SHA256、
    // 解压（不许跳出目录），再用 Windows 自带的 PnPUtil 装里面的 INF（驱动本身的签名由 Windows 检查）。
    static int DriverZip(string result, string source, string sha256, bool dry, string root) {
        string name = Path.GetFileName(source);
        if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("驱动包应该是 .zip");
        string dir = Path.Combine(root, "msi");
        Prepare(root, dir);
        string zip = Path.Combine(dir, name), unpack = Path.Combine(dir, Path.GetFileNameWithoutExtension(name));
        try {
            File.Copy(source, zip, true);
            string got;
            using (var algorithm = SHA256.Create())
            using (var s = File.OpenRead(zip)) got = BitConverter.ToString(algorithm.ComputeHash(s)).Replace("-", "");
            if (!got.Equals(sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("SHA256 校验不对，已丢弃");
            if (Directory.Exists(unpack)) Directory.Delete(unpack, true);
            string top = Path.GetFullPath(unpack) + Path.DirectorySeparatorChar;
            int infs = 0;
            using (var archive = System.IO.Compression.ZipFile.OpenRead(zip)) {
                foreach (var e in archive.Entries) {
                    string to = Path.GetFullPath(Path.Combine(unpack, e.FullName));
                    if (!to.StartsWith(top, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("驱动包里有越界的路径，已丢弃");
                    if (e.FullName.EndsWith("/") || e.FullName.EndsWith("\\")) { Directory.CreateDirectory(to); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    System.IO.Compression.ZipFileExtensions.ExtractToFile(e, to, true);
                    if (to.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)) infs++;
                }
            }
            if (infs == 0) throw new InvalidDataException("驱动包里没有驱动（INF）");
            if (dry) { Write(result, "ok"); return 0; }
            string pnputil = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
            int code = RunWatched(new ProcessStartInfo(pnputil, "/add-driver \"" + Path.Combine(unpack, "*.inf") + "\" /subdirs /install") { WorkingDirectory = unpack, UseShellExecute = false, CreateNoWindow = true });
            Write(result, "exit " + code);
            return code;
        } finally {
            try { File.Delete(zip); } catch (Exception) { }
            try { if (Directory.Exists(unpack)) Directory.Delete(unpack, true); } catch (Exception) { }
        }
    }

    static void Write(string path, string text) {
        try { File.WriteAllText(path, text); } catch (Exception) { }
    }

    static void Prepare(string root, string dir) {
        Directory.CreateDirectory(root);
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(true, false);
        var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
        Directory.SetAccessControl(root, sec);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
    }

    static string Hash(string file) {
        using (var algorithm = SHA1.Create())
        using (var s = File.OpenRead(file)) return BitConverter.ToString(algorithm.ComputeHash(s)).Replace("-", "");
    }

    // ---- Authenticode: WinVerifyTrust for the chain, then the signer must be Intel Corporation ----

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FileInfo {
        public uint cbStruct;
        public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TrustData {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData, pSIPClientData;
        public uint dwUIChoice, fdwRevocationChecks, dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData, pwszURLReference;
        public uint dwProvFlags, dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, ref TrustData data);

    static void CheckSignature(string file) {
        var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");  // WINTRUST_ACTION_GENERIC_VERIFY_V2
        var info = new FileInfo { cbStruct = (uint)Marshal.SizeOf(typeof(FileInfo)), pcwszFilePath = file };
        IntPtr pInfo = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(FileInfo)));
        try {
            Marshal.StructureToPtr(info, pInfo, false);
            var data = new TrustData {
                cbStruct = (uint)Marshal.SizeOf(typeof(TrustData)), dwUIChoice = 2 /* WTD_UI_NONE */, fdwRevocationChecks = 0,
                dwUnionChoice = 1 /* WTD_CHOICE_FILE */, pFile = pInfo, dwStateAction = 0, dwProvFlags = 0x80 /* WTD_REVOCATION_CHECK_NONE */,
            };
            int status = WinVerifyTrust(IntPtr.Zero, action, ref data);
            if (status != 0) throw new InvalidDataException(string.Format("安装程序签名无效（0x{0:X8}），已丢弃", status));
        } finally {
            Marshal.DestroyStructure(pInfo, typeof(FileInfo));
            Marshal.FreeHGlobal(pInfo);
        }
        var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(file));
        string org = cert.GetNameInfo(X509NameType.SimpleName, false) ?? "";
        if (cert.Subject.IndexOf("O=Intel Corporation", StringComparison.OrdinalIgnoreCase) < 0)
            throw new InvalidDataException("安装程序不是 Intel 签名的（" + org + "），已丢弃");
    }
}
