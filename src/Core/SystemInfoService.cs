using System;
using System.Globalization;
using Microsoft.Win32;

namespace Reusual.Core
{
    public static class SystemInfoService
    {
        public static SystemSnapshot Collect()
        {
            var s = new SystemSnapshot { ComputerName = Environment.MachineName };
            try
            {
                var cs = Wmi.First("SELECT Manufacturer,Model,TotalPhysicalMemory FROM Win32_ComputerSystem");
                if (cs != null)
                {
                    s.Manufacturer = Wmi.Str(cs, "Manufacturer");
                    s.Model = Wmi.Str(cs, "Model");
                    var mem = Wmi.Long(cs, "TotalPhysicalMemory");
                    if (mem > 0) s.Memory = $"{mem / 1024d / 1024 / 1024:0.0} GB";
                }
            }
            catch (Exception ex) { Log.Warn("系统", "读取计算机信息失败：" + ex.Message); }

            try
            {
                var os = Wmi.First("SELECT Caption,Version,BuildNumber,OSArchitecture,LastBootUpTime FROM Win32_OperatingSystem");
                if (os != null)
                {
                    s.OsName = Wmi.Str(os, "Caption").Replace("Microsoft ", "");
                    s.OsVersion = Wmi.Str(os, "Version");
                    s.Architecture = Wmi.Str(os, "OSArchitecture");
                    s.LastBoot = Wmi.Date(os, "LastBootUpTime");
                    int.TryParse(Wmi.Str(os, "BuildNumber"), out var build);
                    s.BuildNumber = build;
                    s.OsBuild = Wmi.Str(os, "BuildNumber");
                }
            }
            catch (Exception ex) { Log.Warn("系统", "读取系统版本失败：" + ex.Message); }

            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (key != null)
                    {
                        s.DisplayVersion = Convert.ToString(key.GetValue("DisplayVersion") ?? key.GetValue("ReleaseId") ?? "", CultureInfo.InvariantCulture);
                        var ubr = key.GetValue("UBR");
                        if (ubr != null && !string.IsNullOrEmpty(s.OsBuild)) s.OsBuild += "." + Convert.ToString(ubr, CultureInfo.InvariantCulture);
                    }
                }
            }
            catch { }

            try
            {
                var bios = Wmi.First("SELECT SMBIOSBIOSVersion FROM Win32_BIOS");
                if (bios != null) s.Bios = Wmi.Str(bios, "SMBIOSBIOSVersion");
                var cpu = Wmi.First("SELECT Name FROM Win32_Processor");
                if (cpu != null) s.Cpu = Wmi.Str(cpu, "Name").Trim();
            }
            catch { }

            // Windows 11 的 Caption 有时仍为 Windows 10，按 Build 号修正
            if (s.BuildNumber >= 22000 && (s.OsName ?? "").Contains("Windows 10"))
                s.OsName = s.OsName.Replace("Windows 10", "Windows 11");
            return s;
        }

        public static void LogSnapshot(string module, SystemSnapshot s)
        {
            Log.Info(module, "系统信息：");
            Log.Output(module, $"计算机：{s.ComputerName}  ({s.Manufacturer} {s.Model})");
            Log.Output(module, $"Windows：{s.OsText}  {s.BuildText}  {s.Architecture}");
            Log.Output(module, $"BIOS：{s.Bios}   CPU：{s.Cpu}   内存：{s.Memory}");
            Log.Output(module, $"运行权限：{(Shell.IsAdmin ? "管理员" : "普通用户")}   已运行：{s.UptimeText}");
        }
    }
}
