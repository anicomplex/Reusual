using System;
using System.Linq;
using System.Management;
using System.Threading.Tasks;

namespace Reusual.Core
{
    public enum RestoreResult { Created, RecentExists, Disabled, Failed }

    /// <summary>系统还原点。注意：24 小时内已有还原点时 Windows 会直接跳过创建却仍返回成功，所以必须前后对比序号。</summary>
    public static class RestorePoint
    {
        private const string Scope = @"root\default";
        private static bool _doneThisRun;

        public sealed class Item
        {
            public long Sequence { get; set; }
            public string Description { get; set; }
            public DateTime? Time { get; set; }
        }

        public static Item Latest()
        {
            try
            {
                return Wmi.Query("SELECT SequenceNumber,Description,CreationTime FROM SystemRestore", Scope, 20)
                    .Select(o => new Item { Sequence = Wmi.Long(o, "SequenceNumber"), Description = Wmi.Str(o, "Description"), Time = Wmi.Date(o, "CreationTime") })
                    .OrderByDescending(x => x.Sequence).FirstOrDefault();
            }
            catch { return null; }
        }

        /// <summary>每次运行最多创建一次。返回结果与给用户看的说明。</summary>
        public static async Task<(RestoreResult Result, string Text)> EnsureAsync(string reason)
        {
            if (_doneThisRun) return (RestoreResult.RecentExists, "本次运行已创建过");
            var r = await Task.Run(() => Create(reason));
            if (r.Result == RestoreResult.Created || r.Result == RestoreResult.RecentExists) _doneThisRun = true;
            if (r.Result == RestoreResult.Created) ChangeJournal.Info("系统", "已创建系统还原点", r.Text + "。需要整体回退时，运行 rstrui.exe 选择它。");
            return r;
        }

        private static (RestoreResult Result, string Text) Create(string reason)
        {
            var before = Latest();
            uint rc;
            try
            {
                using (var cls = new ManagementClass(new ManagementScope(Scope), new ManagementPath("SystemRestore"), null))
                using (var args = cls.GetMethodParameters("CreateRestorePoint"))
                {
                    args["Description"] = AppPaths.AppName + "：" + reason;
                    args["RestorePointType"] = 12u;  // MODIFY_SETTINGS
                    args["EventType"] = 100u;        // BEGIN_SYSTEM_CHANGE
                    using (var ret = cls.InvokeMethod("CreateRestorePoint", args, new InvokeMethodOptions { Timeout = TimeSpan.FromMinutes(3) }))
                        rc = Convert.ToUInt32(ret?["ReturnValue"] ?? 0u);
                }
            }
            catch (Exception ex) { return (RestoreResult.Failed, ex.Message); }
            if (rc == 1058 || rc == 0x80070422) return (RestoreResult.Disabled, "系统保护未开启");
            if (rc != 0) return (RestoreResult.Failed, "返回码 " + rc);
            var after = Latest();
            if (after != null && (before == null || after.Sequence > before.Sequence)) return (RestoreResult.Created, $"还原点 #{after.Sequence}");
            if (after?.Time != null && DateTime.Now - after.Time.Value < TimeSpan.FromHours(24))
                return (RestoreResult.RecentExists, $"沿用 {after.Time.Value:MM-dd HH:mm} 的还原点（Windows 每 24 小时只建一个）");
            return (RestoreResult.Disabled, "系统没有真正创建还原点，可能未开启系统保护");
        }
    }
}
