using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Reusual.Core
{
    /// <summary>共享打印的一个修复项。应用后可以随时恢复。</summary>
    public sealed class ShareFixItem : Observable
    {
        private bool? _on;
        private bool _recommended;
        public string Id { get; set; }
        public string Title { get; set; }
        public string Detail { get; set; }
        /// <summary>非空表示会降低安全性，应用前必须向用户说明。</summary>
        public string Risk { get; set; }
        public string RegTarget { get; set; }
        public uint RegValue { get; set; }

        public bool IsHost => Id.StartsWith("host.", StringComparison.Ordinal);
        public bool IsRisky => Risk != null;
        public string RiskText => IsRisky ? "会降低安全性" : "安全";
        public string RiskKind => IsRisky ? Kind.Warn : Kind.Ok;
        /// <summary>null 表示还没有读取。</summary>
        public bool? On
        {
            get => _on;
            set { if (Set(ref _on, value)) { Raise(nameof(StateText)); Raise(nameof(StateKind)); Raise(nameof(ActionText)); Raise(nameof(CanAct)); } }
        }
        /// <summary>查询的错误代码推荐使用这一项。</summary>
        public bool Recommended { get => _recommended; set => Set(ref _recommended, value); }
        public string StateText => _on == null ? "未检查" : _on.Value ? "已启用" : "未启用";
        public string StateKind => _on == null ? Kind.Muted : _on.Value ? (IsRisky ? Kind.Warn : Kind.Ok) : Kind.Muted;
        public bool CanRevert => RegTarget != null;
        public string ActionText => _on == true ? (CanRevert ? "恢复默认" : "已就绪") : "应用";
        public bool CanAct => _on != true || CanRevert;
    }

    /// <summary>局域网共享打印机的检测与修复。安全的办法排在前面；会降低安全性的单独标出。</summary>
    public static class ShareFix
    {
        public const string M = "共享打印";
        private const string FirewallGroup = "@FirewallAPI.dll,-28502"; // 文件和打印机共享（与系统语言无关的标识）
        private const int PrivateProfile = 2;

        public static ObservableCollection<ShareFixItem> Items { get; } = new ObservableCollection<ShareFixItem>
        {
            new ShareFixItem { Id = "host.services", Title = "启动共享打印所需的服务", Detail = "确保 Print Spooler 与 Server 服务正在运行。" },
            new ShareFixItem { Id = "host.firewall", Title = "放行文件和打印机共享", Detail = "只在“专用网络”上放行，公用网络（如咖啡馆 Wi-Fi）不受影响。" },
            new ShareFixItem
            {
                Id = "host.rpclistener", Title = "同时监听命名管道", Detail = "让主机同时接受新旧两种连接方式，解决 Windows 11 22H2 之后与旧系统之间的 0x00000709。",
                Risk = "主机会多接受一种较旧的打印连接方式（命名管道）。微软默认关闭它，属于安全加固的一部分。只建议在家里或办公室的可信网络使用。",
                RegTarget = JournalRules.RegRpcListener, RegValue = 7,
            },
            new ShareFixItem
            {
                Id = "host.rpcprivacy", Title = "兼容旧版 RPC 连接", Detail = "解决 0x0000011b 的最后手段。请先把两台电脑的 Windows 更新都装到最新再试。",
                Risk = "这会关闭微软为修补 CVE-2021-1678 加上的保护：同一网络内的攻击者可能借打印服务冒用你的登录身份。只建议在完全可信的网络临时使用，两台电脑都更新好后请点“恢复默认”。",
                RegTarget = JournalRules.RegPrint, RegValue = 0,
            },
            new ShareFixItem { Id = "client.services", Title = "启动连接共享打印机所需的服务", Detail = "确保 Print Spooler 与 Workstation 服务正在运行。" },
            new ShareFixItem
            {
                Id = "client.namedpipe", Title = "改用命名管道连接", Detail = "让这台电脑用旧方式连接主机。主机系统较旧、又没法改主机设置时使用。",
                Risk = "这台电脑连接所有共享打印机时都会改用较旧的命名管道方式，安全性低于默认的 RPC over TCP。连接旧主机的需求消失后请点“恢复默认”。",
                RegTarget = JournalRules.RegRpcClient, RegValue = 1,
            },
        };

        public static ShareFixItem Get(string id) => Items.First(i => i.Id == id);

        // ================================================================ 状态
        public static async Task RefreshAsync()
        {
            foreach (var i in Items) i.On = await Task.Run(() => ReadState(i));
        }

        private static bool? ReadState(ShareFixItem i)
        {
            try
            {
                if (i.RegTarget != null) return RegistryTweaks.Read(i.RegTarget) == i.RegValue;
                switch (i.Id)
                {
                    case "host.services": return Running("Spooler") && Running("LanmanServer");
                    case "client.services": return Running("Spooler") && Running("LanmanWorkstation");
                    case "host.firewall": return FirewallEnabled();
                }
            }
            catch (Exception ex) { Log.Output(M, $"读取“{i.Title}”状态失败：{(ex.InnerException ?? ex).Message}"); }
            return null;
        }

        private static bool Running(string service)
        {
            using (var sc = new ServiceController(service)) return sc.Status == ServiceControllerStatus.Running;
        }

        private static bool? FirewallEnabled()
        {
            var t = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (t == null) return null;
            var policy = Activator.CreateInstance(t);
            return (bool)t.InvokeMember("IsRuleGroupEnabled", BindingFlags.InvokeMethod, null, policy, new object[] { PrivateProfile, FirewallGroup });
        }

        // ================================================================ 应用 / 恢复
        public static async Task ApplyAsync(ShareFixItem i)
        {
            Log.Step(M, "应用：" + i.Title);
            // 中途出错也要重新读取状态：设置可能已经写入，不能让界面还显示“未启用”
            try
            {
                if (i.RegTarget != null) await WriteAndRestartAsync(i, i.RegValue, i.Title);
                else if (i.Id == "host.firewall") await EnableFirewallAsync();
                else await StartServicesAsync("Spooler", i.IsHost ? "LanmanServer" : "LanmanWorkstation");
            }
            finally { i.On = await Task.Run(() => ReadState(i)); }
            if (i.On == false) throw new InvalidOperationException("已执行，但复查时没有生效。可能被公司组策略或安全软件覆盖。");
            Log.Ok(M, i.Title + "：已生效。");
        }

        public static async Task RevertAsync(ShareFixItem i)
        {
            if (!i.CanRevert) return;
            Log.Step(M, "恢复默认：" + i.Title);
            try { await WriteAndRestartAsync(i, null, "恢复默认：" + i.Title); }
            finally { i.On = await Task.Run(() => ReadState(i)); }
        }

        private static async Task WriteAndRestartAsync(ShareFixItem i, uint? value, string title)
        {
            if (!await Task.Run(() => RegistryTweaks.Apply(i.RegTarget, value, M, title))) return;
            try { await PrinterService.RestartSpoolerAsync(); }
            catch (Exception ex) { throw new InvalidOperationException("设置已写入，但" + ex.Message + " 重启电脑后生效。", ex); }
        }

        private static async Task StartServicesAsync(params string[] names)
        {
            foreach (var name in names)
            {
                using (var sc = new ServiceController(name))
                {
                    if (BluetoothService.StartTypeOf(sc) == "Disabled")
                    {
                        await UndoService.SetServiceStartAsync(name, "Automatic");
                        ChangeJournal.Add(ChangeKind.ServiceStart, M, "启用服务：" + sc.DisplayName, name,
                            new Dictionary<string, string> { ["start"] = "Disabled" }, new Dictionary<string, string> { ["start"] = "Automatic" });
                        sc.Refresh();
                    }
                    if (sc.Status == ServiceControllerStatus.Running) continue;
                    await Task.Run(() => { sc.Start(); sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20)); });
                    Log.Output(M, $"{name}：已启动");
                }
            }
        }

        /// <summary>按“控制面板 → 高级共享设置”同样的方式只为专用网络启用规则组，并记下实际新启用了哪些规则。</summary>
        private static async Task EnableFirewallAsync()
        {
            var r = await Shell.PowerShellAsync(
                "$ErrorActionPreference='Stop';$g='" + FirewallGroup + "';" +
                "function On{@(Get-NetFirewallRule -Group $g|Where-Object{\"$($_.Enabled)\" -eq 'True'}|ForEach-Object{$_.Name})};" +
                "$a=On;(New-Object -ComObject HNetCfg.FwPolicy2).EnableRuleGroup(" + PrivateProfile + ",$g,$true);" +
                "$b=On;'RULES='+(($b|Where-Object{$a -notcontains $_}) -join ';')", 90);
            var m = Regex.Match(r.StdOut ?? "", @"^RULES=(.*?)\s*$", RegexOptions.Multiline);
            if (!r.Success || !m.Success) throw new InvalidOperationException("修改防火墙失败：" + r.Combined);
            var rules = m.Groups[1].Value.Trim();
            if (rules.Length == 0) { Log.Output(M, "相关规则本来就已启用。"); return; }
            Log.Output(M, $"新启用 {rules.Split(';').Length} 条规则（仅专用网络）。");
            ChangeJournal.Add(ChangeKind.Firewall, M, "放行文件和打印机共享（专用网络）", FirewallGroup, null, new Dictionary<string, string> { ["rules"] = rules });
        }

        public static async Task DisableFirewallRulesAsync(string[] names)
        {
            var list = string.Join(",", names.Select(Shell.PsQuote));
            // 只停用确实属于“文件和打印机共享”的规则，台账被改动过也动不了别的规则
            var r = await Shell.PowerShellAsync(
                "$ErrorActionPreference='Stop';foreach($n in @(" + list + ")){$x=Get-NetFirewallRule -Name $n -ErrorAction SilentlyContinue;" +
                "if($x -and $x.Group -eq '" + FirewallGroup + "'){Disable-NetFirewallRule -Name $n}}", 90);
            if (!r.Success) throw new InvalidOperationException("恢复防火墙规则失败：" + r.Combined);
        }

        // ================================================================ 连接检测
        /// <summary>从本机逐步检查到主机的连接，每一步给出结论。只读，不做修改。</summary>
        public static async Task<List<Finding>> CheckAsync(string host, string share)
        {
            Log.Step(M, $"检测到 {host} 的连接");
            var list = new List<Finding>();
            void Add(string kind, string title, string detail)
            {
                list.Add(new Finding { Kind = kind, Module = M, Title = title, Detail = detail });
                Log.Output(M, $"{(kind == Kind.Ok ? "通过" : kind == Kind.Error ? "失败" : "注意")}：{title}　{detail}");
            }

            var publicNet = await Task.Run(() => PublicNetworks());
            if (publicNet.Count > 0)
                Add(Kind.Warn, "当前网络被设为“公用”", $"{string.Join("、", publicNet)}：公用网络下 Windows 会隐藏本机并拦截共享。如果是家里或办公室，请在“设置 → 网络”里改为“专用”。");

            IPAddress[] ips = null;
            try
            {
                var dns = Dns.GetHostAddressesAsync(host);
                if (await Task.WhenAny(dns, Task.Delay(6000)) == dns) ips = await dns;
            }
            catch (SocketException) { }
            if (ips == null || ips.Length == 0)
            {
                Add(Kind.Error, $"找不到电脑“{host}”", "名称解析失败。确认拼写、对方已开机且在同一网络；也可以直接用对方的 IP 地址再试。");
                return list;
            }
            var ip = ips.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? ips[0];
            Add(Kind.Ok, "能找到这台电脑", $"{host} → {ip}");

            bool ping = false;
            try { using (var p = new Ping()) ping = (await p.SendPingAsync(ip, 2000)).Status == IPStatus.Success; } catch (PingException) { }
            bool smb = await CanConnectAsync(ip, 445), rpc = await CanConnectAsync(ip, 135);
            if (!smb)
            {
                Add(Kind.Error, "对方的共享端口（445）连不上", ping ? "能 Ping 通但共享被拦截：请在主机上运行本工具，使用“放行文件和打印机共享”。" : "Ping 也没有回应：先确认对方开着机、没有睡眠，且两台电脑连着同一个路由器。");
                return list;
            }
            Add(Kind.Ok, "对方的共享端口（445）可以连接", "SMB 正常。");
            if (rpc) Add(Kind.Ok, "对方的 RPC 端口（135）可以连接", "支持默认的 RPC over TCP 打印。");
            else Add(Kind.Warn, "对方的 RPC 端口（135）连不上", "新版 Windows 默认用它来打印，常导致 0x00000709。请在主机上使用“放行文件和打印机共享”。");

            var view = await Shell.RunAsync(Shell.Sys("net.exe"), "view \\\\" + host, 30);
            if (!view.Success)
            {
                var m = Regex.Match(view.Combined, @"(?:error|错误)\s*(\d+)", RegexOptions.IgnoreCase);
                var known = m.Success ? PrintErrorCatalog.All.FirstOrDefault(e => e.Code == uint.Parse(m.Groups[1].Value)) : null;
                Add(Kind.Error, known?.Title ?? "无法列出对方的共享", known == null ? view.Combined.Replace("\r\n", " ") : known.Cause + " " + known.Steps[0]);
            }
            else if (!string.IsNullOrEmpty(share))
            {
                bool found = view.StdOut.Replace("\r\n", "\n").Split('\n').Any(l => l.StartsWith(share + " ", StringComparison.OrdinalIgnoreCase));
                if (found) Add(Kind.Ok, $"找到共享“{share}”", "网络没有问题。如果添加时仍然报错，请在上面输入错误代码查看处理办法。");
                else Add(Kind.Warn, $"对方没有名为“{share}”的共享", "请在主机的“打印机属性 → 共享”里核对共享名。名称很长时 Windows 会截断显示，也可能因此没有匹配到。");
            }
            else Add(Kind.Ok, "可以访问对方的共享", "网络与登录都没有问题。");
            return list;
        }

        private static List<string> PublicNetworks()
        {
            try { return Wmi.Query("SELECT Name,NetworkCategory FROM MSFT_NetConnectionProfile", @"root\StandardCimv2", 10).Where(o => Wmi.Long(o, "NetworkCategory") == 0).Select(o => Wmi.Str(o, "Name")).ToList(); }
            catch { return new List<string>(); }
        }

        private static async Task<bool> CanConnectAsync(IPAddress ip, int port)
        {
            try
            {
                using (var c = new TcpClient(ip.AddressFamily))
                {
                    var t = c.ConnectAsync(ip, port);
                    if (await Task.WhenAny(t, Task.Delay(3000)) != t) { _ = t.ContinueWith(x => x.Exception, TaskContinuationOptions.OnlyOnFaulted); return false; }
                    await t;
                    return true;
                }
            }
            catch (SocketException) { return false; }
        }

        /// <summary>调用 Windows 自带的添加流程，驱动安装与提示都由系统处理。</summary>
        public static void AddPrinter(string host, string share)
            => Shell.Open(Shell.Sys("rundll32.exe"), $"printui.dll,PrintUIEntry /in /n \"\\\\{host}\\{share}\"");
    }
}
