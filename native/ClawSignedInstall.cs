using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;

// Intel driver installers for the 系统 page's update list (12-13). The agent downloads the installer
// from downloadmirror.intel.com without rights and starts this program elevated:
//   ClawSignedInstall.exe <result file> <installer> <sha1> [--dry] [installer switches...]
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
            int at = 3;
            bool dry = args.Length > at && args[at] == "--dry";
            if (dry) at++;
            string switches = string.Join(" ", args, at, args.Length - at);
            if (switches.IndexOfAny(new[] { '&', '|', '>', '<', '^', '"' }) >= 0) throw new ArgumentException("安装参数不对");
            if (sha1.Length != 40) throw new ArgumentException("缺少 SHA1");
            string name = Path.GetFileName(source);
            if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("只运行 .exe 安装程序");
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ClawToolbox", "Updates");
            string dir = Path.Combine(root, "intel");
            Prepare(root, dir);
            string file = Path.Combine(dir, name);
            File.Copy(source, file, true);
            if (!Hash(file).Equals(sha1, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("SHA1 校验不对，已丢弃");
            CheckSignature(file);
            if (dry) { File.Delete(file); Write(result, "ok"); return 0; }
            var start = new ProcessStartInfo(file, switches) { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true };
            using (var p = Process.Start(start)) {
                if (!p.WaitForExit(90 * 60 * 1000)) throw new TimeoutException("安装程序 90 分钟还没结束");
                try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                Write(result, "exit " + p.ExitCode);
                return p.ExitCode;
            }
        } catch (Exception e) {
            Write(result, e.Message);
            return Failed;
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
