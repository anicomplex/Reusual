using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Win32;

namespace Reusual.Core
{
    /// <summary>读写 HKLM 下的 DWORD。目标统一写作 “路径|值名”，且只允许 JournalRules 白名单里的三项。</summary>
    public static class RegistryTweaks
    {
        private static RegistryKey Hklm => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Default);

        public static uint? Read(string target)
        {
            Split(target, out var path, out var name);
            try
            {
                using (var root = Hklm)
                using (var key = root.OpenSubKey(path))
                    return key?.GetValue(name) is int v ? unchecked((uint)v) : (uint?)null;
            }
            catch { return null; }
        }

        public static string ReadText(string target)
        {
            var v = Read(target);
            return v == null ? ChangeRecord.Absent : v.Value.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>value 为 null 时删除该值（恢复系统默认）。</summary>
        public static void Write(string target, uint? value)
        {
            if (!string.Equals(target, JournalRules.RegPrint, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(target, JournalRules.RegRpcClient, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(target, JournalRules.RegRpcListener, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("不允许修改这个注册表项：" + target);
            Split(target, out var path, out var name);
            using (var root = Hklm)
            {
                if (value == null)
                {
                    using (var key = root.OpenSubKey(path, true)) key?.DeleteValue(name, false);
                    return;
                }
                using (var key = root.CreateSubKey(path)) key.SetValue(name, unchecked((int)value.Value), RegistryValueKind.DWord);
            }
        }

        /// <summary>写入并记入台账。原值与新值相同时不做任何事。</summary>
        public static bool Apply(string target, uint? value, string module, string title)
        {
            var old = ReadText(target);
            var now = value == null ? ChangeRecord.Absent : value.Value.ToString(CultureInfo.InvariantCulture);
            if (old == now) return false;
            Write(target, value);
            ChangeJournal.Add(ChangeKind.RegDword, module, title, target, new Dictionary<string, string> { ["value"] = old }, new Dictionary<string, string> { ["value"] = now });
            return true;
        }

        private static void Split(string target, out string path, out string name)
        {
            var i = target.LastIndexOf('|');
            path = target.Substring(0, i); name = target.Substring(i + 1);
        }
    }
}
