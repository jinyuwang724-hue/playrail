// 手柄连接状态（手柄页右上角那几枚胶囊）。看设备树里现在在线的 HID 手柄，不看 XInput 槽位：
// 映射层开着时槽位里永远有一个 ViGEm 虚拟手柄，HidHide 又会把真手柄从应用眼前藏掉，槽位说明不了真手柄在不在；
// 设备树两样都不受影响，也不用打开设备。
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace ClawLibrary.Data;

public sealed record PadInfo(string Name, bool Bluetooth);

public sealed record PadStatus(bool BuiltIn, PadInfo[] External)
{
    public string Key => $"{BuiltIn}|{string.Join("|", External.Select(p => $"{p.Name},{p.Bluetooth}"))}";
}

public static class PadDevices
{
    /// <summary>设备树上的一个 HID 设备：硬件 ID、容器（同一只手柄的几个接口同一个容器）、从自己往上的实例 ID、USB 上报的名字。</summary>
    internal sealed record Node(string[] HardwareIds, Guid Container, string[] Chain, string? BusName);

    private static readonly Regex Ids = new(@"VID[_&](?:[0-9A-F]{2,4})?([0-9A-F]{4})[_&]PID[_&]([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Address = new(@"[_&]([0-9A-F]{12})(?=[_\\]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>后台线程调用。</summary>
    public static PadStatus Read() => Classify(Nodes(), BtDevices.ConnectedNames);

    /// <summary>bluetooth = 现在连着的蓝牙设备（地址 → 名字），问不到 = null；只有真有蓝牙手柄时才会去问。</summary>
    internal static PadStatus Classify(IEnumerable<Node> nodes, Func<Dictionary<string, string>?> bluetooth)
    {
        bool builtIn = false;
        var pads = new List<PadInfo>();
        var seen = new HashSet<string>();
        Dictionary<string, string>? names = null;
        bool asked = false;
        foreach (var n in nodes)
        {
            if (IsBuiltIn(n.Chain[0])) { builtIn = true; continue; }   // 机身手柄换模式时接口会变，设备在就算
            if (!IsPad(n.HardwareIds) || IsVirtual(n.Chain)) continue;
            bool bt = n.Chain.Any(c => c.StartsWith("BTH", StringComparison.OrdinalIgnoreCase));
            string? btName = null;
            if (bt)
            {
                // 低功耗蓝牙手柄关机后 HID 设备还留在设备树里，要再看蓝牙连没连着
                if (!asked) { asked = true; names = bluetooth(); }
                string? addr = n.Chain.Select(c => Address.Match(c)).FirstOrDefault(m => m.Success)?.Groups[1].Value.ToUpperInvariant();
                if (names != null && addr != null && !names.TryGetValue(addr, out btName)) continue;
            }
            string id = n.Container != Guid.Empty ? n.Container.ToString() : n.Chain.Length > 1 ? n.Chain[1] : n.Chain[0];
            if (seen.Add(id)) pads.Add(new PadInfo(Name(n, btName), bt));
        }
        return new PadStatus(builtIn, pads.OrderBy(p => p.Name, StringComparer.Ordinal).ThenBy(p => p.Bluetooth).ToArray());
    }

    private static bool IsBuiltIn(string id) => id.Contains("VID_0DB0&PID_190", StringComparison.OrdinalIgnoreCase);

    /// <summary>HID 用途：通用桌面页的 摇杆（4）/ 游戏手柄（5）。</summary>
    private static bool IsPad(string[] hw) => hw.Any(h => h.Equals("HID_DEVICE_UP:0001_U:0004", StringComparison.OrdinalIgnoreCase)
        || h.Equals("HID_DEVICE_UP:0001_U:0005", StringComparison.OrdinalIgnoreCase));

    /// <summary>真手柄往上一定经过 PCI / ACPI 上的控制器；虚拟手柄（ViGEm 等）直接挂在软件总线 ROOT\… 下面。</summary>
    private static bool IsVirtual(string[] chain)
    {
        foreach (var c in chain)
        {
            if (c.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) || c.StartsWith(@"ACPI\", StringComparison.OrdinalIgnoreCase)) return false;
            if (c.StartsWith(@"ROOT\", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static string Name(Node n, string? btName)
    {
        var m = n.Chain.Select(c => Ids.Match(c)).FirstOrDefault(x => x.Success);
        string known = m == null ? "" : (m.Groups[1].Value + ":" + m.Groups[2].Value).ToUpperInvariant() switch
        {
            "054C:0CE6" => "DualSense",
            "054C:0DF2" => "DualSense Edge",
            "054C:05C4" or "054C:09CC" or "054C:0BA0" => "DualShock 4",
            "057E:2009" => "Switch Pro",
            "045E:028E" or "045E:0719" => "Xbox 360",
            "045E:0B00" or "045E:0B05" or "045E:0B22" or "045E:02E3" => "Xbox Elite",
            var x when x.StartsWith("045E:") => "Xbox",
            _ => "",
        };
        if (known.Length > 0) return known + " 手柄";
        string? own = !string.IsNullOrWhiteSpace(btName) ? btName : n.BusName;
        return string.IsNullOrWhiteSpace(own) ? "外接手柄" : own.Trim();
    }

    // ---------------- 设备树 ----------------

    [StructLayout(LayoutKind.Sequential)]
    private struct PropKey { public Guid Fmt; public uint Pid; }

    private static readonly Guid DeviceFmt = new("a45c254e-df1c-4efd-8020-67d146a850e0");
    private static readonly PropKey HardwareIdsKey = new() { Fmt = DeviceFmt, Pid = 3 };
    private static readonly PropKey ContainerKey = new() { Fmt = new("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), Pid = 2 };
    private static readonly PropKey BusNameKey = new() { Fmt = new("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), Pid = 4 };

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern uint CM_Get_Device_ID_List_SizeW(out uint len, string filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern uint CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint len, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll")] private static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);
    [DllImport("cfgmgr32.dll")] private static extern uint CM_Get_Parent(out uint parent, uint node, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern uint CM_Get_Device_IDW(uint node, [Out] char[] buffer, uint len, uint flags);
    [DllImport("cfgmgr32.dll")] private static extern uint CM_Get_DevNode_PropertyW(uint node, in PropKey key, out uint type, [Out] byte[] buffer, ref uint size, uint flags);

    private static List<Node> Nodes()
    {
        const uint filter = 0x1 | 0x100;   // 按枚举器（HID）、只要在线的
        var nodes = new List<Node>();
        char[] list = [];
        uint rc = 0x1A;
        for (int tries = 0; tries < 3 && rc == 0x1A; tries++)   // CR_BUFFER_SMALL：两次调用之间正好插进来一个
        {
            if ((rc = CM_Get_Device_ID_List_SizeW(out uint len, "HID", filter)) != 0) break;
            list = new char[len];
            rc = CM_Get_Device_ID_ListW("HID", list, len, filter);
        }
        if (rc != 0) throw new InvalidOperationException($"CM_Get_Device_ID_List 0x{rc:X}");
        foreach (var id in new string(list).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (CM_Locate_DevNodeW(out uint node, id, 0) != 0) continue;
            if (CM_Get_DevNode_Status(out uint status, out _, node, 0) != 0 || (status & 0x400) != 0) continue;   // DN_HAS_PROBLEM：被停用 / 没起来
            var hw = Text(node, HardwareIdsKey)?.Split('\0', StringSplitOptions.RemoveEmptyEntries) ?? [];
            if (!IsBuiltIn(id) && !IsPad(hw)) continue;
            var chain = new List<string> { id };
            string? bus = null;
            for (uint at = node; chain.Count < 16 && CM_Get_Parent(out uint up, at, 0) == 0; at = up)
            {
                var buf = new char[201];
                if (CM_Get_Device_IDW(up, buf, 201, 0) != 0) break;
                string pid = new string(buf).TrimEnd('\0');
                chain.Add(pid);
                if (pid.StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase)) bus = Text(up, BusNameKey)?.TrimEnd('\0') ?? bus;
            }
            var c = Bytes(node, ContainerKey);
            nodes.Add(new Node(hw, c is { Length: 16 } ? new Guid(c) : Guid.Empty, chain.ToArray(), bus));
        }
        return nodes;
    }

    private static byte[]? Bytes(uint node, PropKey key)
    {
        var buf = new byte[4096];
        uint size = (uint)buf.Length;
        return CM_Get_DevNode_PropertyW(node, key, out _, buf, ref size, 0) == 0 ? buf[..(int)size] : null;
    }

    private static string? Text(uint node, PropKey key) => Bytes(node, key) is { } b ? Encoding.Unicode.GetString(b) : null;
}
