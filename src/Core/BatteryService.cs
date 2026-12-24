using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Reusual.Core
{
    public sealed class BatteryInfo
    {
        public string Address { get; set; }
        public string Name { get; set; }
        public int Percent { get; set; }
        public bool Connected { get; set; }
        public string PercentText => Percent + "%";
        public string StateText => Connected ? "已连接" : "未连接 · 上次的电量";
        public string Kind => !Connected ? Core.Kind.Muted : Percent <= GuardEngine.LowBattery ? Core.Kind.Error : Percent <= 40 ? Core.Kind.Warn : Core.Kind.Ok;
    }

    /// <summary>
    /// 读取蓝牙设备电量（SetupAPI 设备属性，与 Windows 设置页同一来源）。
    /// 只有设备自己上报电量时才读得到；未连接时系统保留的是上次的数值。
    /// </summary>
    public static class BatteryService
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct PropKey { public Guid Id; public uint Pid; public PropKey(string g, uint p) { Id = new Guid(g); Pid = p; } }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_ID_List_SizeW")]
        private static extern int IdListSize(out uint length, string filter, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_ID_ListW")]
        private static extern int IdList(string filter, [Out] char[] buffer, uint length, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Locate_DevNodeW")]
        private static extern int Locate(out uint node, string id, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_DevNode_PropertyW")]
        private static extern int GetProperty(uint node, ref PropKey key, out uint type, [Out] byte[] buffer, ref uint size, uint flags);

        private const uint FilterEnumerator = 0x1, FilterPresent = 0x100;
        private static readonly PropKey Battery = new PropKey("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2);
        private static readonly PropKey IsConnected = new PropKey("83DA6326-97A6-4088-9453-A1923F573B29", 15);
        private static readonly PropKey NameKey = new PropKey("B725F130-47EF-101A-A5F1-02608C9EEBAC", 10);

        public static List<BatteryInfo> Read()
        {
            var map = new Dictionary<string, BatteryInfo>();
            var names = new Dictionary<string, string>();
            var connected = new HashSet<string>();
            try
            {
                foreach (var bus in new[] { "BTHENUM", "BTHLE", "BTHLEDEVICE" })
                foreach (var id in Enumerate(bus))
                {
                    var addr = BluetoothId.Address(id);
                    if (addr == null || Locate(out var node, id, 0) != 0) continue;
                    if (id.IndexOf("\\DEV_", StringComparison.OrdinalIgnoreCase) >= 0) names[addr] = Text(node, NameKey) ?? names.GetValue(addr);
                    if (Byte(node, IsConnected) is byte c && c != 0) connected.Add(addr);
                    if (Byte(node, Battery) is byte p && p <= 100 && !map.ContainsKey(addr)) map[addr] = new BatteryInfo { Address = addr, Percent = p };
                }
            }
            catch (EntryPointNotFoundException) { }
            catch (DllNotFoundException) { }
            foreach (var b in map.Values) { b.Name = names.GetValue(b.Address) ?? "蓝牙设备"; b.Connected = connected.Contains(b.Address); }
            return map.Values.OrderByDescending(b => b.Connected).ThenBy(b => b.Name).ToList();
        }

        private static string GetValue(this Dictionary<string, string> d, string k) => d.TryGetValue(k, out var v) ? v : null;

        private static IEnumerable<string> Enumerate(string enumerator)
        {
            uint flags = FilterEnumerator | FilterPresent;
            if (IdListSize(out var len, enumerator, flags) != 0 || len <= 1) return new string[0];
            var buffer = new char[len];
            return IdList(enumerator, buffer, len, flags) != 0 ? new string[0] : new string(buffer).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
        }

        private static byte? Byte(uint node, PropKey key)
        {
            var b = new byte[16]; uint size = 16;
            return GetProperty(node, ref key, out _, b, ref size, 0) == 0 && size == 1 ? b[0] : (byte?)null;
        }

        private static string Text(uint node, PropKey key)
        {
            var b = new byte[1024]; uint size = 1024;
            return GetProperty(node, ref key, out _, b, ref size, 0) == 0 && size > 2 ? Encoding.Unicode.GetString(b, 0, (int)size).TrimEnd('\0') : null;
        }
    }
}
