using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;

namespace Reusual.Core
{
    public sealed class CommandResult
    {
        public int ExitCode { get; set; }
        public string StdOut { get; set; } = "";
        public string StdErr { get; set; } = "";
        public bool TimedOut { get; set; }

        public bool Success => ExitCode == 0 && !TimedOut;

        public string Combined
        {
            get
            {
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(StdOut)) parts.Add(StdOut.Trim());
                if (!string.IsNullOrWhiteSpace(StdErr)) parts.Add(StdErr.Trim());
                return string.Join(Environment.NewLine, parts);
            }
        }
    }

    /// <summary>
    /// 进程与系统工具调用。所有系统工具都按绝对路径解析，避免 WOW64 重定向与 PATH 劫持。
    /// </summary>
    public static class Shell
    {
        [DllImport("kernel32.dll")] private static extern uint GetOEMCP();

        [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int n);
        [DllImport("kernel32.dll")] private static extern bool AttachConsole(int pid);

        /// <summary>是否从命令行启动（有可用的标准输出，或能附着到父进程的控制台）。</summary>
        public static bool HasParentConsole
        {
            get { var h = GetStdHandle(-11); return h != IntPtr.Zero && h != new IntPtr(-1) || AttachConsole(-1); }
        }

        public static bool IsWindows => Environment.OSVersion.Platform == PlatformID.Win32NT;

        public static bool IsAdmin
        {
            get
            {
                try
                {
                    using (var id = WindowsIdentity.GetCurrent())
                        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                }
                catch { return false; }
            }
        }

        public static string SystemDir
        {
            get
            {
                var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                // 32 位进程在 64 位系统上需要走 Sysnative 才能拿到真正的 System32
                if (!Environment.Is64BitProcess && Environment.Is64BitOperatingSystem)
                {
                    var sysnative = Path.Combine(win, "Sysnative");
                    if (Directory.Exists(sysnative)) return sysnative;
                }
                return Environment.SystemDirectory;
            }
        }

        public static string Sys(string exe) => Path.Combine(SystemDir, exe);
        public static string PowerShellExe => Path.Combine(SystemDir, "WindowsPowerShell", "v1.0", "powershell.exe");

        private static Encoding _oem;
        public static Encoding OemEncoding
        {
            get
            {
                if (_oem != null) return _oem;
                try { _oem = Encoding.GetEncoding((int)GetOEMCP()); }
                catch { _oem = Encoding.Default; }
                return _oem;
            }
        }

        public static string Quote(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return "\"\"";
            if (arg.IndexOfAny(new[] { ' ', '\t', '"', '&', '^', '|' }) < 0) return arg;
            var sb = new StringBuilder("\"");
            int slashes = 0;
            foreach (var c in arg)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') { sb.Append('\\', slashes * 2 + 1); sb.Append('"'); slashes = 0; continue; }
                sb.Append('\\', slashes); slashes = 0; sb.Append(c);
            }
            sb.Append('\\', slashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        public static string JoinArgs(IEnumerable<string> args) => string.Join(" ", args.Select(Quote));

        public static Task<CommandResult> RunAsync(string file, string arguments, int timeoutSeconds = 90, Encoding encoding = null, string workingDir = null)
        {
            return Task.Run(() => Run(file, arguments, timeoutSeconds, encoding, workingDir));
        }

        public static CommandResult Run(string file, string arguments, int timeoutSeconds = 90, Encoding encoding = null, string workingDir = null)
        {
            var result = new CommandResult();
            try
            {
                var psi = new ProcessStartInfo(file, arguments ?? "")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = encoding ?? OemEncoding,
                    StandardErrorEncoding = encoding ?? OemEncoding,
                    WorkingDirectory = workingDir ?? AppPaths.BaseDir,
                };
                using (var p = new Process { StartInfo = psi })
                {
                    var stdout = new StringBuilder();
                    var stderr = new StringBuilder();
                    p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (stdout) stdout.AppendLine(e.Data); };
                    p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (stderr) stderr.AppendLine(e.Data); };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(timeoutSeconds * 1000))
                    {
                        result.TimedOut = true;
                        try { p.Kill(); } catch { }
                        result.ExitCode = 124;
                        stderr.AppendLine($"命令执行超时（{timeoutSeconds} 秒）。");
                    }
                    else
                    {
                        p.WaitForExit();
                        result.ExitCode = p.ExitCode;
                    }
                    lock (stdout) result.StdOut = stdout.ToString();
                    lock (stderr) result.StdErr = stderr.ToString();
                }
            }
            catch (Exception ex)
            {
                result.ExitCode = 1;
                result.StdErr = ex.Message;
            }
            return result;
        }

        /// <summary>以 -EncodedCommand 方式执行 PowerShell 脚本，输出统一为 UTF-8。</summary>
        public static Task<CommandResult> PowerShellAsync(string script, int timeoutSeconds = 90)
        {
            var full = "$ErrorActionPreference='Continue';$ProgressPreference='SilentlyContinue';" +
                       "try{[Console]::OutputEncoding=[System.Text.Encoding]::UTF8;$OutputEncoding=[System.Text.Encoding]::UTF8}catch{};" +
                       script;
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
            var args = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded;
            return RunAsync(PowerShellExe, args, timeoutSeconds, new UTF8Encoding(false));
        }

        public static string PsQuote(string value) => "'" + (value ?? "").Replace("'", "''") + "'";

        public static Task<CommandResult> PnpUtilAsync(string arguments, int timeoutSeconds = 120)
            => RunAsync(Sys("pnputil.exe"), arguments, timeoutSeconds);

        /// <summary>打开 URI / 程序 / 文件夹（不等待）。</summary>
        public static bool Open(string target, string args = null)
        {
            try
            {
                var psi = new ProcessStartInfo(target) { UseShellExecute = true };
                if (!string.IsNullOrEmpty(args)) psi.Arguments = args;
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("系统", $"无法打开 {target}：{ex.Message}");
                return false;
            }
        }

        public static void OpenFolder(string path)
        {
            try
            {
                Directory.CreateDirectory(path);
                Process.Start(new ProcessStartInfo("explorer.exe", Quote(path)) { UseShellExecute = true });
            }
            catch (Exception ex) { Log.Error("系统", $"无法打开目录：{ex.Message}"); }
        }

        /// <summary>以管理员身份重新启动本程序。返回 true 表示新进程已启动。</summary>
        public static bool RelaunchAsAdmin(string extraArgs = "")
        {
            try
            {
                var exe = Process.GetCurrentProcess().MainModule.FileName;
                var psi = new ProcessStartInfo(exe, extraArgs)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WorkingDirectory = AppPaths.BaseDir,
                };
                Process.Start(psi);
                return true;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                Log.Warn("系统", "已取消管理员权限请求。");
                return false;
            }
            catch (Exception ex)
            {
                Log.Error("系统", "启动管理员权限失败：" + ex.Message);
                return false;
            }
        }
    }
}
