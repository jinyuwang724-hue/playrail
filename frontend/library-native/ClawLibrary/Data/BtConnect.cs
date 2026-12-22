// 已配对、没连上的蓝牙设备在面板里直接连（12-22：jinyu 的规矩是不跳系统设置）。
// Windows 没有「连接这台蓝牙设备」的公开接口，按设备种类分三条路：
//  1. 音频（耳机 / 音箱）：找到这台设备的音频端点（按 ContainerId 对），对它背后的蓝牙音频驱动发
//     KSPROPSETID_BtAudio / KSPROPERTY_ONESHOT_RECONNECT（系统「声音」面板里「连接」按钮走的就是这个）。
//  2. 低功耗（BLE 手柄 / 鼠标 / 键盘）：打开设备并读一次 GATT 服务（不用缓存），系统就会去连；HID 设备连上后由系统接管。
//  3. 经典蓝牙其它（经典 HID 手柄等）：主机只能「呼叫」一下（读 RFCOMM 服务），大多数手柄只接受自己发起重连，
//     连不上时提示按一下设备上的电源 / 主页键。
// AOT 下不能用 [ComImport]，COM 调用全部走 vtable 函数指针。
using System.Runtime.InteropServices;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace ClawLibrary.Data;

internal static class BtConnect
{
    internal enum Result { Connected, NeedsDevice, Failed }

    internal const string ContainerProp = "System.Devices.Aep.ContainerId";

    internal static async Task<Result> ConnectAsync(QamWireless.Entry e)
    {
        var dev = e.Device;
        if (dev == null) return Result.Failed;
        Guid? container = dev.Properties.TryGetValue(ContainerProp, out var c) && c is Guid g ? g : null;
        bool le = QamWireless.IsLowEnergy(e);

        if (container is { } cid && !le)
        {
            int n = await Task.Run(() => AudioReconnect(cid));
            Log.Info($"bt connect {e.Name}: audio reconnect sent to {n} filters");
            if (n > 0 && await WaitConnected(e.Id, 10000)) return Result.Connected;
        }
        if (le)
        {
            using var d = await BluetoothLEDevice.FromIdAsync(e.Id);
            if (d == null) return Result.Failed;
            try { await d.GetGattServicesAsync(BluetoothCacheMode.Uncached); } catch (Exception ex) { Log.Warn($"bt connect gatt: {ex.Message}"); }
            for (int i = 0; i < 40; i++)
            {
                if (d.ConnectionStatus == BluetoothConnectionStatus.Connected) return Result.Connected;
                await Task.Delay(200);
            }
            return Result.NeedsDevice;
        }
        using (var d = await BluetoothDevice.FromIdAsync(e.Id))
        {
            if (d == null) return Result.Failed;
            try { await d.GetRfcommServicesAsync(BluetoothCacheMode.Uncached); } catch (Exception ex) { Log.Warn($"bt connect rfcomm: {ex.Message}"); }
        }
        return await WaitConnected(e.Id, 4000) ? Result.Connected : Result.NeedsDevice;
    }

    private static async Task<bool> WaitConnected(string id, int ms)
    {
        for (int t = 0; t < ms; t += 250)
        {
            try
            {
                var now = await DeviceInformation.CreateFromIdAsync(id, ["System.Devices.Aep.IsConnected"], DeviceInformationKind.AssociationEndpoint);
                if (now.Properties.TryGetValue("System.Devices.Aep.IsConnected", out var v) && v is true) return true;
            }
            catch { }
            await Task.Delay(250);
        }
        return false;
    }

    // ── 音频：MMDevice → IDeviceTopology → 连接器对面的 KS 滤波器 → IKsControl ──
    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid IID_IDeviceTopology = new("2A07407E-6497-4A18-9787-32F79BD0D98F");
    private static readonly Guid IID_IKsControl = new("28F54685-06FD-11D2-B27A-00A0C9223196");
    private static readonly Guid KSPROPSETID_BtAudio = new("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D");
    private static readonly Guid PKEY_Device_ContainerId_fmtid = new("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C");

    [StructLayout(LayoutKind.Sequential)] private struct PropKey { public Guid Fmtid; public uint Pid; }
    [StructLayout(LayoutKind.Sequential)] private struct KsProp { public Guid Set; public uint Id; public uint Flags; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct PropVariant { [FieldOffset(0)] public ushort Vt; [FieldOffset(8)] public IntPtr P; }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr r, uint flags);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("ole32.dll")] private static extern int CoCreateInstance(in Guid clsid, IntPtr outer, uint ctx, in Guid iid, out IntPtr ppv);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant pv);
    [DllImport("ole32.dll")] private static extern void CoTaskMemFree(IntPtr p);

    private static unsafe void** Vt(IntPtr o) => *(void***)o;
    private static unsafe void Release(IntPtr o) { if (o != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Vt(o)[2])(o); }

    /// <summary>给 ContainerId 对得上的每个音频端点背后的蓝牙音频驱动发一次重连；返回发出去的个数。</summary>
    private static unsafe int AudioReconnect(Guid container)
    {
        int init = CoInitializeEx(IntPtr.Zero, 0);   // COINIT_MULTITHREADED
        IntPtr en = IntPtr.Zero, coll = IntPtr.Zero;
        var done = new HashSet<string>();
        try
        {
            if (CoCreateInstance(CLSID_MMDeviceEnumerator, IntPtr.Zero, 1 /*INPROC*/, IID_IMMDeviceEnumerator, out en) < 0) return 0;
            // EnumAudioEndpoints(eAll, DEVICE_STATE_ALL)
            if (((delegate* unmanaged[Stdcall]<IntPtr, int, uint, IntPtr*, int>)Vt(en)[3])(en, 2, 0xF, &coll) < 0) return 0;
            uint count = 0;
            ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Vt(coll)[3])(coll, &count);
            for (uint i = 0; i < count; i++)
            {
                IntPtr ep = IntPtr.Zero;
                if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vt(coll)[4])(coll, i, &ep) < 0) continue;
                try
                {
                    if (EndpointContainer(ep) != container) continue;
                    foreach (var filter in Filters(ep))
                        if (done.Add(filter) && Reconnect(en, filter)) Log.Info($"bt audio reconnect → {filter}");
                }
                finally { Release(ep); }
            }
        }
        catch (Exception ex) { Log.Warn($"bt audio reconnect: {ex.Message}"); }
        finally { Release(coll); Release(en); if (init >= 0) CoUninitialize(); }
        return done.Count;
    }

    private static unsafe Guid? EndpointContainer(IntPtr ep)
    {
        IntPtr store = IntPtr.Zero;
        if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vt(ep)[4])(ep, 0 /*STGM_READ*/, &store) < 0) return null;
        try
        {
            var key = new PropKey { Fmtid = PKEY_Device_ContainerId_fmtid, Pid = 2 };
            var pv = new PropVariant();
            if (((delegate* unmanaged[Stdcall]<IntPtr, PropKey*, PropVariant*, int>)Vt(store)[5])(store, &key, &pv) < 0) return null;
            try { return pv.Vt == 72 /*VT_CLSID*/ && pv.P != IntPtr.Zero ? *(Guid*)pv.P : null; }
            finally { PropVariantClear(ref pv); }
        }
        finally { Release(store); }
    }

    /// <summary>端点拓扑里每个连接器对面的设备 id（蓝牙音频驱动的 KS 滤波器）。</summary>
    private static unsafe List<string> Filters(IntPtr ep)
    {
        var list = new List<string>();
        IntPtr topo = IntPtr.Zero;
        var iid = IID_IDeviceTopology;
        if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)Vt(ep)[3])(ep, &iid, 1, IntPtr.Zero, &topo) < 0) return list;
        try
        {
            uint n = 0;
            ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Vt(topo)[3])(topo, &n);
            for (uint k = 0; k < n; k++)
            {
                IntPtr con = IntPtr.Zero;
                if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vt(topo)[4])(topo, k, &con) < 0) continue;
                try
                {
                    IntPtr s = IntPtr.Zero;
                    if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vt(con)[10])(con, &s) >= 0 && s != IntPtr.Zero)
                    {
                        list.Add(Marshal.PtrToStringUni(s)!);
                        CoTaskMemFree(s);
                    }
                }
                finally { Release(con); }
            }
        }
        finally { Release(topo); }
        return list;
    }

    private static unsafe bool Reconnect(IntPtr en, string filterId)
    {
        IntPtr dev = IntPtr.Zero, ks = IntPtr.Zero;
        fixed (char* id = filterId)
            if (((delegate* unmanaged[Stdcall]<IntPtr, char*, IntPtr*, int>)Vt(en)[5])(en, id, &dev) < 0) return false;
        try
        {
            var iid = IID_IKsControl;
            if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)Vt(dev)[3])(dev, &iid, 1, IntPtr.Zero, &ks) < 0) return false;
            var p = new KsProp { Set = KSPROPSETID_BtAudio, Id = 0 /*ONESHOT_RECONNECT*/, Flags = 1 /*GET*/ };
            uint ret = 0;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, KsProp*, uint, IntPtr, uint, uint*, int>)Vt(ks)[3])(ks, &p, (uint)sizeof(KsProp), IntPtr.Zero, 0, &ret);
            if (hr < 0) Log.Warn($"bt audio reconnect {filterId}: 0x{hr:X8}");
            return hr >= 0;
        }
        finally { Release(ks); Release(dev); }
    }
}
