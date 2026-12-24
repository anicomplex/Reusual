using System;
using System.IO;
using System.Reflection;

namespace Reusual.Core
{
    public static class AppPaths
    {
        public const string AppName = "归常";
        public const string AppNameEn = "Reusual";

        public static string Version
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                return $"{v.Major}.{v.Minor}.{v.Build}";
            }
        }

        public static string BaseDir { get; } = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');

        private static string _projectDir;
        /// <summary>
        /// 项目根目录：包含 drivers 文件夹的目录。发布时即 exe 所在目录；
        /// 开发时会向上查找，便于从 bin 目录直接运行。
        /// </summary>
        public static string ProjectDir
        {
            get
            {
                if (_projectDir != null) return _projectDir;
                var dir = new DirectoryInfo(BaseDir);
                for (int i = 0; i < 6 && dir != null; i++, dir = dir.Parent)
                {
                    if (Directory.Exists(Path.Combine(dir.FullName, "drivers")))
                        return _projectDir = dir.FullName;
                }
                return _projectDir = BaseDir;
            }
        }

        public static string DriversDir => Path.Combine(ProjectDir, "drivers");
        public static string ManifestPath => Path.Combine(DriversDir, "manifest.json");
        public static string BackupDir => Path.Combine(ProjectDir, "backups");
        /// <summary>删除驱动前导出的备份。放在用户数据目录，这样换新版本程序后仍然能撤销。</summary>
        public static string DriverBackupDir => Path.Combine(SettingsDir, "driver-backups");
        /// <summary>v2.1 把驱动备份放在程序目录里，撤销旧记录时到这里找。</summary>
        public static string LegacyDriverBackupDir => Path.Combine(BackupDir, "drivers");
        public static string ReportDir => Path.Combine(ProjectDir, "reports");

        public static string Resolve(string relative)
        {
            if (string.IsNullOrEmpty(relative)) return null;
            return Path.Combine(ProjectDir, relative.Replace('/', '\\'));
        }

        /// <summary>沿用改名前的目录名，升级后设置、撤销记录和历史都能接着用。</summary>
        public static string SettingsDir
        {
            get
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OneClickRepair");
                try { Directory.CreateDirectory(dir); } catch { }
                return dir;
            }
        }
    }
}
