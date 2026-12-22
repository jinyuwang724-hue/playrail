// dotnet run：手柄连接状态的分类规则，最后读一次本机设备树（只打印）。
using ClawLibrary.Data;

string[] pad = ["HID_DEVICE_SYSTEM_GAME", "HID_DEVICE_UP:0001_U:0005", "HID_DEVICE"];
int failed = 0;
void Check(string what, PadStatus got, bool builtIn, params PadInfo[] ext)
{
    string want = new PadStatus(builtIn, ext).Key;
    if (got.Key == want) { Console.WriteLine($"ok    {what}"); return; }
    failed++; Console.WriteLine($"FAIL  {what}: got {got.Key}, want {want}");
}
PadDevices.Node N(string[] hw, string container, string? bus, params string[] chain) =>
    new(hw, container.Length == 0 ? Guid.Empty : new Guid(container.PadLeft(32, '0')), chain, bus);
Dictionary<string, string>? None() => new();

var claw = N(pad, "", "Xbox360 Controller for Windows", @"HID\VID_0DB0&PID_1901&IG_01\8&2631FBB7&0&0000", @"USB\VID_0DB0&PID_1901&IG_01\7&DDFA26&0&01", @"USB\VID_0DB0&PID_1901\0001", @"USB\ROOT_HUB30\4&0", @"PCI\VEN_8086&DEV_E47D\3");
var vigem = N(pad, "1", "Virtual Xbox 360 Controller", @"HID\VID_045E&PID_028E&IG_00\3&8968588&0&0000", @"USB\VID_045E&PID_028E&IG_00\2&0", @"USB\VID_045E&PID_028E\01", @"ROOT\SYSTEM\0002", @"HTREE\ROOT\0");
var xusb = N(pad, "2", "Controller", @"HID\VID_045E&PID_0B12&IG_00\9&1", @"USB\VID_045E&PID_0B12&IG_00\8&1", @"USB\VID_045E&PID_0B12\X", @"USB\ROOT_HUB30\4&0", @"PCI\VEN_8086\3", @"ACPI\PNP0A08\0", @"ACPI_HAL\PNP0C08\0", @"ROOT\ACPI_HAL\0000");
var ds5 = N(pad, "3", null, @"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002054C_PID&0CE6\8&1", @"BTHENUM\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002054C_PID&0CE6\7&1&0&A0AB51112233_C00000000", @"BTH\MS_BTHBRB\6&1", @"USB\VID_8087&PID_0033\5&1", @"PCI\VEN_8086\3");
var xble = N(pad, "4", null, @"HID\{00001812-0000-1000-8000-00805F9B34FB}&DEV&VID_045E&PID_0B13&REV_0509&IG_00\9&1", @"BTHLEDEVICE\{00001812-0000-1000-8000-00805F9B34FB}_DEV_VID&02045E_PID&0B13_REV&0509_C83F26AABBCC\8&1", @"BTHLE\DEV_C83F26AABBCC\7&1", @"BTH\MS_BTHLE\6&1", @"USB\VID_8087&PID_0033\5&1", @"PCI\VEN_8086\3");
var other = N(pad, "5", "8BitDo Ultimate", @"HID\VID_2DC8&PID_3106\7&1", @"USB\VID_2DC8&PID_3106\Y", @"USB\ROOT_HUB30\4&0", @"PCI\VEN_8086\3");
var mouse = N(["HID_DEVICE_UP:0001_U:0002"], "6", "Mouse", @"HID\VID_046D&PID_C077\7&1", @"USB\VID_046D&PID_C077\Z", @"PCI\VEN_8086\3");

Check("机身 + 虚拟", PadDevices.Classify([claw, vigem], None), true);
Check("只剩虚拟", PadDevices.Classify([vigem], None), false);
Check("USB Xbox，和 ROOT\\ACPI_HAL 不混", PadDevices.Classify([claw, vigem, xusb], None), true, new PadInfo("Xbox 手柄", false));
Check("同一只的两个接口算一只", PadDevices.Classify([xusb, xusb with { Chain = [@"HID\VID_045E&PID_0B12&IG_00\9&2", .. xusb.Chain[1..]] }], None), false, new PadInfo("Xbox 手柄", false));
Check("经典蓝牙连着", PadDevices.Classify([ds5], () => new() { ["A0AB51112233"] = "Wireless Controller" }), false, new PadInfo("DualSense 手柄", true));
Check("低功耗蓝牙连着", PadDevices.Classify([xble], () => new() { ["C83F26AABBCC"] = "Xbox Wireless Controller" }), false, new PadInfo("Xbox 手柄", true));
Check("低功耗蓝牙断开、设备还留着", PadDevices.Classify([claw, xble], None), true);
Check("蓝牙状态问不到：设备在就算连着", PadDevices.Classify([xble], () => null), false, new PadInfo("Xbox 手柄", true));
Check("不认识的用设备自己的名字", PadDevices.Classify([other, mouse], None), false, new PadInfo("8BitDo Ultimate", false));

PadDevices.Read();
var sw = System.Diagnostics.Stopwatch.StartNew();
var real = PadDevices.Read();
Console.WriteLine($"本机：{real.Key}（{sw.ElapsedMilliseconds} ms）");
return failed;
