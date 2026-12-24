using System;
using System.Collections.Generic;
using System.Globalization;
using System.Management;

namespace Reusual.Core
{
    public static class Wmi
    {
        public static List<ManagementObject> Query(string wql, string scope = @"root\cimv2", int timeoutSeconds = 60)
        {
            var list = new List<ManagementObject>();
            var options = new EnumerationOptions { ReturnImmediately = true, Rewindable = false, Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
            using (var searcher = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(wql), options))
            {
                foreach (ManagementBaseObject o in searcher.Get())
                {
                    if (o is ManagementObject mo) list.Add(mo);
                }
            }
            return list;
        }

        public static ManagementObject First(string wql, string scope = @"root\cimv2")
        {
            var list = Query(wql, scope);
            return list.Count > 0 ? list[0] : null;
        }

        /// <summary>WQL 字符串字面量转义（单引号包裹）。</summary>
        public static string Escape(string value) => (value ?? "").Replace("\\", "\\\\").Replace("'", "\\'");

        public static object Raw(ManagementBaseObject o, string prop)
        {
            try { return o[prop]; } catch { return null; }
        }

        public static string Str(ManagementBaseObject o, string prop)
        {
            var v = Raw(o, prop);
            return v == null ? "" : Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        public static bool Bool(ManagementBaseObject o, string prop, bool fallback = false)
        {
            var v = Raw(o, prop);
            if (v is bool b) return b;
            return fallback;
        }

        public static long Long(ManagementBaseObject o, string prop)
        {
            var v = Raw(o, prop);
            if (v == null) return 0;
            try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); } catch { return 0; }
        }

        public static DateTime? Date(ManagementBaseObject o, string prop)
        {
            var s = Str(o, prop);
            if (string.IsNullOrEmpty(s)) return null;
            try { return ManagementDateTimeConverter.ToDateTime(s); } catch { return null; }
        }

        /// <summary>调用 WMI 实例方法，返回 ReturnValue（无返回值时为 0）。</summary>
        public static uint Invoke(ManagementObject o, string method, params object[] args)
        {
            var r = o.InvokeMethod(method, args);
            if (r == null) return 0;
            try { return Convert.ToUInt32(r, CultureInfo.InvariantCulture); } catch { return 0; }
        }
    }
}
