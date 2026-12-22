// 12-22 jinyu「120 Hz 的屏幕只有 60 帧的动画很卡」：动画每一帧都由合成器线程算（dwmcorei 的「DWM Compositor Thread」），
// 混合架构的 CPU 上系统常把它放在小核、低频上跑，一帧要 7–9 ms，赶不上 120 Hz 的 8.3 ms。
// 这里告诉系统这条线程要性能优先（HighQoS，不走能效模式）；画面、动画曲线都不变。游戏库不在前台时撤掉，不跟游戏抢。
using System.Runtime.InteropServices;

namespace ClawLibrary.Stage;

internal static unsafe class FrameThreads
{
    [StructLayout(LayoutKind.Sequential)] private struct PowerThrottling { public uint Version, ControlMask, StateMask; }
    [DllImport("kernel32.dll")] private static extern nint OpenThread(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint h);
    [DllImport("kernel32.dll")] private static extern int GetThreadDescription(nint h, out nint text);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint p);
    [DllImport("kernel32.dll")] private static extern bool SetThreadInformation(nint h, int cls, void* info, uint size);
    [DllImport("kernel32.dll")] private static extern bool SetThreadPriority(nint h, int pri);
    [DllImport("kernel32.dll")] private static extern bool SetThreadSelectedCpuSets(nint h, uint* ids, uint count);
    [DllImport("kernel32.dll")] private static extern bool GetSystemCpuSetInformation(byte* info, uint len, out uint need, nint process, uint flags);

    private const uint SetLimited = 0x0400, QueryLimited = 0x0800, SetInfo = 0x0020;

    /// <summary>最快那一档核心的 CPU set 编号（按 EfficiencyClass）；所有核一样快时返回空。</summary>
    internal static uint[] FastSets()
    {
        GetSystemCpuSetInformation(null, 0, out uint need, 0, 0);
        if (need == 0) return [];
        var buf = new byte[need];
        var list = new List<(uint Id, byte Eff)>();
        fixed (byte* b = buf)
        {
            if (!GetSystemCpuSetInformation(b, need, out need, 0, 0)) return [];
            // SYSTEM_CPU_SET_INFORMATION：Size(4) Type(4) Id(4) Group(2) LogicalProcessorIndex(1) CoreIndex(1) LastLevelCacheIndex(1) NumaNodeIndex(1) EfficiencyClass(1)…
            for (uint o = 0; o + 24 <= need;) { uint size = *(uint*)(b + o); if (size == 0) break; list.Add((*(uint*)(b + o + 8), b[o + 18])); o += size; }
        }
        if (list.Count == 0) return [];
        byte top = list.Max(x => x.Eff);
        return list.All(x => x.Eff == top) ? [] : list.Where(x => x.Eff == top).Select(x => x.Id).ToArray();
    }

    /// <summary>对名字里带 Compositor 的线程设 QoS / 核心；返回动了几条。</summary>
    internal static int Apply(bool high, bool pin, int priority = 0)
    {
        int n = 0;
        var sets = pin ? FastSets() : [];
        foreach (System.Diagnostics.ProcessThread t in System.Diagnostics.Process.GetCurrentProcess().Threads)
        {
            nint h = OpenThread(SetLimited | QueryLimited | SetInfo, false, (uint)t.Id);
            if (h == 0) continue;
            try
            {
                string name = "";
                if (GetThreadDescription(h, out nint p) >= 0 && p != 0) { name = Marshal.PtrToStringUni(p) ?? ""; LocalFree(p); }
                if (!name.Contains("Compositor", StringComparison.OrdinalIgnoreCase)) continue;
                var s = new PowerThrottling { Version = 1, ControlMask = high ? 1u : 0u, StateMask = 0 };
                bool a = SetThreadInformation(h, 3, &s, (uint)sizeof(PowerThrottling));   // ThreadPowerThrottling
                bool c; fixed (uint* ids = sets) c = SetThreadSelectedCpuSets(h, sets.Length == 0 ? null : ids, (uint)sets.Length);
                bool d = SetThreadPriority(h, priority);
                n++;
                Log.Info($"compositor thread {t.Id} \"{name}\": high {high} ({a}) sets [{string.Join(",", sets)}] ({c}) priority {priority} ({d})");
            }
            finally { CloseHandle(h); }
        }
        return n;
    }
}
