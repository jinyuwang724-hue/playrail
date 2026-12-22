using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace ClawLibrary.Data;

/// <summary>首页顶栏蓝牙图标的状态（12-22 jinyu：做成全套）。数字越往后越具体；Off 不画。</summary>
public enum BtIcon { Off = 0, Idle = 1, Connected = 2, Headphones = 3, Speaker = 4, Gamepad = 5, Keyboard = 6, Mouse = 7, Phone = 8 }

/// <summary>蓝牙开没开、连着什么设备。设备种类看经典蓝牙的设备类别 / 低功耗蓝牙的外观值，按设备 id 记住，每秒刷新时不重复问。</summary>
public static class BtDevices
{
    private static readonly Dictionary<string, BtIcon> Kinds = new();
    // 同时连着几样时显示哪个：声音设备最要紧，其次手柄
    private static readonly BtIcon[] Order = { BtIcon.Headphones, BtIcon.Speaker, BtIcon.Gamepad, BtIcon.Keyboard, BtIcon.Mouse, BtIcon.Phone };

    /// <summary>后台线程调用（同步等 WinRT）。</summary>
    public static BtIcon Status()
    {
        try
        {
            bool on = false;
            foreach (var r in Radio.GetRadiosAsync().AsTask().GetAwaiter().GetResult())
                if (r.Kind == RadioKind.Bluetooth && r.State == RadioState.On) on = true;
            if (!on) return BtIcon.Off;
            var found = new HashSet<BtIcon>();
            foreach (var d in Find(BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected))) found.Add(Kind(d.Id, le: false));
            foreach (var d in Find(BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected))) found.Add(Kind(d.Id, le: true));
            if (found.Count == 0) return BtIcon.Idle;
            foreach (var k in Order) if (found.Contains(k)) return k;
            return BtIcon.Connected;
        }
        catch (Exception ex) { Log.Warn($"bluetooth status: {ex.Message}"); return BtIcon.Off; }
    }

    /// <summary>现在连着的蓝牙设备：地址（12 位大写十六进制）→ 名字；问不到 = null。后台线程调用。</summary>
    public static Dictionary<string, string>? ConnectedNames()
    {
        try
        {
            var map = new Dictionary<string, string>();
            foreach (var sel in new[] { BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected),
                                        BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected) })
                foreach (var d in Find(sel)) map[d.Id[(d.Id.LastIndexOf('-') + 1)..].Replace(":", "").ToUpperInvariant()] = d.Name;
            return map;
        }
        catch (Exception ex) { Log.Warn($"bluetooth connected list: {ex.Message}"); return null; }
    }

    private static DeviceInformationCollection Find(string selector) => DeviceInformation.FindAllAsync(selector).AsTask().GetAwaiter().GetResult();

    private static BtIcon Kind(string id, bool le)
    {
        lock (Kinds) if (Kinds.TryGetValue(id, out var k)) return k;
        var kind = BtIcon.Connected;
        try
        {
            if (le)
            {
                using var d = BluetoothLEDevice.FromIdAsync(id).AsTask().GetAwaiter().GetResult();
                if (d == null) return kind;
                kind = FromAppearance(d.Appearance.RawValue);
                Log.Info($"bluetooth le device appearance=0x{d.Appearance.RawValue:X4} -> {kind}");
            }
            else
            {
                using var d = BluetoothDevice.FromIdAsync(id).AsTask().GetAwaiter().GetResult();
                if (d == null) return kind;
                kind = FromClass(d.ClassOfDevice.RawValue);
                Log.Info($"bluetooth device class=0x{d.ClassOfDevice.RawValue:X6} -> {kind}");
            }
        }
        catch (Exception ex) { Log.Warn($"bluetooth kind: {ex.Message}"); }
        lock (Kinds) Kinds[id] = kind;
        return kind;
    }

    /// <summary>设备类别（24 位）：8–12 位主类，2–7 位次类；外设的次类最高两位是 键盘 / 指针。</summary>
    internal static BtIcon FromClass(uint raw)
    {
        uint major = (raw >> 8) & 0x1F, minor = (raw >> 2) & 0x3F;
        switch (major)
        {
            case 2: return BtIcon.Phone;
            case 4: return minor is 5 or 7 or 10 ? BtIcon.Speaker : minor is 1 or 2 or 6 ? BtIcon.Headphones : BtIcon.Connected;
            case 5:
                if ((minor & 0xF) is 1 or 2) return BtIcon.Gamepad;
                if ((minor & 0x10) != 0) return BtIcon.Keyboard;
                if ((minor & 0x20) != 0) return BtIcon.Mouse;
                break;
        }
        return BtIcon.Connected;
    }

    /// <summary>外观值（16 位）：高 10 位大类，低 6 位小类。</summary>
    internal static BtIcon FromAppearance(ushort raw)
    {
        int cat = raw >> 6, sub = raw & 0x3F;
        return cat switch
        {
            1 => BtIcon.Phone,
            0x0F => sub switch { 1 => BtIcon.Keyboard, 2 => BtIcon.Mouse, 3 or 4 => BtIcon.Gamepad, _ => BtIcon.Connected },
            0x21 => BtIcon.Speaker,
            0x25 => BtIcon.Headphones,
            _ => BtIcon.Connected,
        };
    }
}
