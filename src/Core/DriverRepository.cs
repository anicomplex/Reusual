using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Reusual.Core
{
    public sealed class DriverFileEntry
    {
        public string RelativePath { get; set; }
        public long Length { get; set; }
        public string Sha256 { get; set; }
        public string SignatureStatus { get; set; }
        public string Signer { get; set; }
        public string VerifyState { get; set; } = "unchecked"; // unchecked / ok / bad / missing
    }

    public sealed class DriverPackage : Observable
    {
        private string _verifyText = "尚未校验";
        private string _verifyKind = Kind.Muted;
        private double _progress;
        private bool _verifying;

        public string Id { get; set; }
        public string Category { get; set; }
        public string Name { get; set; }
        public string Vendor { get; set; }
        public string Version { get; set; }
        public string Hardware { get; set; }
        public string Root { get; set; }
        public string Inf { get; set; }
        public string Installer { get; set; }
        public string InstallerAlt { get; set; }
        public string InstallerUrl { get; set; }
        public string SupportPage { get; set; }
        public List<DriverFileEntry> Files { get; set; } = new List<DriverFileEntry>();

        public string RootPath => AppPaths.Resolve(Root);
        public string InfPath => AppPaths.Resolve(Inf);
        public string InstallerPath
        {
            get
            {
                var a = AppPaths.Resolve(Installer);
                if (a != null && File.Exists(a)) return a;
                var b = AppPaths.Resolve(InstallerAlt);
                if (b != null && File.Exists(b)) return b;
                return a;
            }
        }

        /// <summary>清单里有这个驱动，但文件没有随程序附带（例如从公开仓库编译的版本）。</summary>
        public bool NotBundled => !InfExists && !Files.Any(f => File.Exists(AppPaths.Resolve(f.RelativePath)));
        public bool InfExists => InfPath != null && File.Exists(InfPath);
        public bool InstallerExists => InstallerPath != null && File.Exists(InstallerPath);
        public int FileCount => Files.Count;
        public long TotalSize => Files.Sum(f => f.Length);
        public string TotalSizeText => PrintJobInfo.FormatBytes(TotalSize);
        public int SignedCount => Files.Count(f => string.Equals(f.SignatureStatus, "Valid", StringComparison.OrdinalIgnoreCase));
        public string CategoryText => Category == "bluetooth" ? "蓝牙" : Category == "printer" ? "打印机" : Category;
        public string Glyph => Category == "bluetooth" ? "\uE702" : "\uE749";
        public string InstallerText => InstallerExists ? Path.GetFileName(InstallerPath) : "未打包（可下载或手动选择）";
        public string InstallerKind => InstallerExists ? Kind.Ok : Kind.Muted;
        public bool CanDownload => !string.IsNullOrEmpty(InstallerUrl);
        public string Summary => $"{FileCount} 个文件 · {TotalSizeText} · {SignedCount} 个已签名";

        public void MarkNotBundled() { VerifyText = "未附带驱动文件"; VerifyKind = Kind.Warn; }

        public string VerifyText { get => _verifyText; set => Set(ref _verifyText, value); }
        public string VerifyKind { get => _verifyKind; set => Set(ref _verifyKind, value); }
        public double Progress { get => _progress; set => Set(ref _progress, value); }
        public bool Verifying { get => _verifying; set => Set(ref _verifying, value); }
    }


    public static class DriverRepository
    {
        public const string M = "驱动";

        public static List<DriverPackage> Load()
        {
            var list = new List<DriverPackage>();
            var path = AppPaths.ManifestPath;
            if (!File.Exists(path))
            {
                Log.Warn(M, $"未找到驱动清单：{path}");
                return list;
            }
            try
            {
                var root = Json.Parse(File.ReadAllText(path, Encoding.UTF8)) as Dictionary<string, object>;
                foreach (var item in root.Arr("packages"))
                {
                    if (!(item is Dictionary<string, object> p)) continue;
                    var pkg = new DriverPackage
                    {
                        Id = p.Str("id"), Category = p.Str("category"), Name = p.Str("name"), Vendor = p.Str("vendor"),
                        Version = p.Str("version"), Hardware = p.Str("hardware"), Root = p.Str("root"), Inf = p.Str("inf"),
                        Installer = p.Str("installer"), InstallerAlt = p.Str("installer_alt"),
                        InstallerUrl = p.Str("installer_url"), SupportPage = p.Str("support_page"),
                    };
                    foreach (var f in p.Arr("files"))
                    {
                        if (!(f is Dictionary<string, object> fd)) continue;
                        var sig = fd.Obj("signature");
                        pkg.Files.Add(new DriverFileEntry
                        {
                            RelativePath = fd.Str("relative_path"),
                            Length = fd.Long("length"),
                            Sha256 = fd.Str("sha256"),
                            SignatureStatus = sig?.Str("status"),
                            Signer = sig?.Str("signer"),
                        });
                    }
                    if (pkg.NotBundled) pkg.MarkNotBundled();
                    list.Add(pkg);
                }
            }
            catch (Exception ex)
            {
                Log.Error(M, "解析驱动清单失败：" + ex.Message);
            }
            return list;
        }

        /// <summary>按清单逐个校验文件 SHA256。</summary>
        public static async Task<(int ok, int bad, int missing)> VerifyAsync(DriverPackage pkg, CancellationToken token = default)
        {
            if (pkg.NotBundled)
            {
                pkg.MarkNotBundled();
                foreach (var f in pkg.Files) f.VerifyState = "missing";
                Log.Warn(M, $"{pkg.Name}：没有附带驱动文件，跳过校验。");
                return (0, 0, pkg.Files.Count);
            }
            pkg.Verifying = true;
            pkg.VerifyText = "正在校验…";
            pkg.VerifyKind = Kind.Info;
            int ok = 0, bad = 0, missing = 0, i = 0;
            Log.Step(M, $"校验驱动包完整性：{pkg.Name}");
            await Task.Run(() =>
            {
                using (var sha = SHA256.Create())
                {
                    foreach (var f in pkg.Files)
                    {
                        token.ThrowIfCancellationRequested();
                        var full = AppPaths.Resolve(f.RelativePath);
                        if (!File.Exists(full))
                        {
                            f.VerifyState = "missing"; missing++;
                            Log.Output(M, $"缺失：{f.RelativePath}");
                        }
                        else
                        {
                            string hash;
                            using (var fs = File.OpenRead(full)) hash = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
                            if (string.Equals(hash, f.Sha256, StringComparison.OrdinalIgnoreCase)) { f.VerifyState = "ok"; ok++; }
                            else { f.VerifyState = "bad"; bad++; Log.Output(M, $"哈希不匹配：{f.RelativePath}"); }
                        }
                        i++;
                        var pct = i * 100.0 / Math.Max(1, pkg.Files.Count);
                        System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() => pkg.Progress = pct));
                    }
                }
            }, token);
            pkg.Verifying = false;
            if (bad == 0 && missing == 0)
            {
                pkg.VerifyText = $"校验通过 · {ok}/{pkg.Files.Count} 个文件完整";
                pkg.VerifyKind = Kind.Ok;
                Log.Ok(M, $"{pkg.Name}：{ok} 个文件全部校验通过。");
            }
            else
            {
                pkg.VerifyText = $"发现问题 · 损坏 {bad} · 缺失 {missing}";
                pkg.VerifyKind = Kind.Error;
                Log.Error(M, $"{pkg.Name}：损坏 {bad} 个，缺失 {missing} 个。建议重新获取驱动文件。");
            }
            return (ok, bad, missing);
        }

        public static async Task<List<DriverStoreEntry>> EnumerateDriverStoreAsync()
        {
            var r = await Shell.PnpUtilAsync("/enum-drivers", 120);
            if (!r.Success && string.IsNullOrWhiteSpace(r.StdOut))
            {
                Log.Error(M, "读取系统驱动库失败：" + r.Combined);
                return new List<DriverStoreEntry>();
            }
            return DriverStoreParser.Parse(r.StdOut);
        }

        public static async Task<bool> DeleteDriverPackageAsync(string publishedName)
        {
            if (!Regex.IsMatch(publishedName ?? "", @"^oem\d+\.inf$", RegexOptions.IgnoreCase))
            {
                Log.Error(M, "只允许删除第三方驱动包（oemN.inf）。");
                return false;
            }
            Log.Step(M, $"删除驱动包：{publishedName}");
            // 先导出再删除；导不出来就不删，保证随时能装回去
            var folder = $"{Path.GetFileNameWithoutExtension(publishedName)}-{DateTime.Now:yyyyMMdd-HHmmss}".ToLowerInvariant();
            var dir = Path.Combine(AppPaths.DriverBackupDir, folder);
            Directory.CreateDirectory(dir);
            var export = await Shell.PnpUtilAsync($"/export-driver {publishedName} {Shell.Quote(dir)}", 180);
            if (!export.Success || Directory.GetFiles(dir, "*.inf").Length == 0)
            {
                Log.Error(M, "导出驱动备份失败，已取消删除：" + export.Combined);
                return false;
            }
            Log.Output(M, "已导出驱动备份：" + dir);
            var r = await Shell.PnpUtilAsync($"/delete-driver {publishedName}", 120);
            Log.Output(M, r.Combined);
            if (r.Success)
            {
                Log.Ok(M, $"已删除 {publishedName}。");
                ChangeJournal.Add(ChangeKind.DriverDelete, M, "删除驱动包：" + publishedName, publishedName, new Dictionary<string, string> { ["folder"] = folder });
            }
            else Log.Warn(M, "删除失败：驱动可能仍被设备使用（可先卸载对应设备）。");
            return r.Success;
        }
    }
}
