using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Reusual.Core
{
    public sealed class PrintError
    {
        public uint Code { get; set; }
        public string Title { get; set; }
        public string Cause { get; set; }
        public string[] Steps { get; set; }
        /// <summary>建议使用的修复项（ShareFixItem.Id），按推荐顺序，安全的在前。</summary>
        public string[] Fixes { get; set; } = new string[0];
        public string CodeText => "0x" + Code.ToString("x8", CultureInfo.InvariantCulture);
        public string StepsText => string.Join("\n", Steps.Select((s, i) => $"{i + 1}. {s}"));
    }

    /// <summary>共享打印机常见错误代码的含义与处理顺序。</summary>
    public static class PrintErrorCatalog
    {
        public static readonly IReadOnlyList<PrintError> All = new[]
        {
            new PrintError
            {
                Code = 0x11b, Title = "两台电脑的打印安全级别不一致",
                Cause = "2021 年 9 月起的 Windows 更新要求共享打印使用加密的 RPC 连接（修补 CVE-2021-1678）。两台电脑有一台更新较旧时，连接会被拒绝。",
                Steps = new[] { "首选：把两台电脑的 Windows 更新都装到最新，然后都重启一次。", "仍然不行，再到共享打印机的那台电脑（主机）上使用“兼容旧版 RPC 连接”。它会关掉这项安全加固，只建议在家里或办公室的可信网络里用，两台都更新好后请撤销。" },
                Fixes = new[] { "host.rpcprivacy" },
            },
            new PrintError
            {
                Code = 0x709, Title = "打印机名无效，或连接方式不被对方接受",
                Cause = "Windows 11 22H2 起，共享打印改用 RPC over TCP；对方系统较旧或防火墙没放行时，就会报这个错误。打印机名写错、被删除或改名也会报它。",
                Steps = new[] { "先确认地址写对：\\\\电脑名\\共享名，共享名以主机上看到的为准。", "在主机上使用“放行文件和打印机共享”，让防火墙允许 RPC。", "在主机上使用“同时监听命名管道”，兼容新旧两种连接方式。", "仍然不行，再在本机使用“改用命名管道连接”。" },
                Fixes = new[] { "host.firewall", "host.rpclistener", "client.namedpipe" },
            },
            new PrintError
            {
                Code = 0x7c, Title = "客户端与主机的打印更新版本不匹配",
                Cause = "2021 年秋季的部分累积更新引入的兼容问题，后续更新已经修复。",
                Steps = new[] { "把两台电脑的 Windows 更新都装到最新并重启。", "重新添加打印机；如果提示安装驱动，选择以管理员身份继续。" },
            },
            new PrintError
            {
                Code = 0x5, Title = "拒绝访问",
                Cause = "本机登录的账户没有权限使用对方共享的打印机，或安装驱动需要管理员权限。",
                Steps = new[] { "用主机上的账户和密码连接：在资源管理器打开 \\\\电脑名，按提示登录并勾选“记住我的凭据”。", "在主机的“打印机属性 → 安全”里，确认该账户勾选了“打印”。", "以管理员身份运行本工具后再添加打印机。" },
            },
            new PrintError
            {
                Code = 0x52e, Title = "用户名或密码不正确",
                Cause = "主机拒绝了这组登录信息。用微软账户登录的主机，用户名要写邮箱，密码是微软账户密码而不是 PIN。",
                Steps = new[] { "打开“凭据管理器 → Windows 凭据”，删除这台主机的旧凭据。", "重新打开 \\\\电脑名，用主机上的账户登录。" },
            },
            new PrintError
            {
                Code = 0x4c3, Title = "已经用另一个账户连着这台主机",
                Cause = "Windows 不允许同一时间用两个账户连接同一台主机。",
                Steps = new[] { "注销或重启本机，断开旧连接。", "在“凭据管理器”里只保留一条这台主机的凭据，再重新连接。" },
            },
            new PrintError
            {
                Code = 0x35, Title = "找不到网络路径",
                Cause = "本机连不到对方电脑：对方关机或睡眠、不在同一个网络、电脑名解析不到，或防火墙拦截了 SMB（445 端口）。",
                Steps = new[] { "确认对方开着机，且两台电脑连着同一个路由器（不要一个连访客 Wi-Fi）。", "用下面的“连接检测”看卡在哪一步。", "在主机上使用“放行文件和打印机共享”。", "电脑名连不上时，换成对方的 IP 地址试试。" },
                Fixes = new[] { "host.services", "host.firewall" },
            },
            new PrintError
            {
                Code = 0x43, Title = "找不到这个共享名",
                Cause = "能连到电脑，但没有叫这个名字的共享打印机。",
                Steps = new[] { "在主机的“打印机属性 → 共享”里确认已勾选“共享这台打印机”，并核对共享名。", "共享名尽量用英文和数字，不要带空格和特殊符号。" },
            },
            new PrintError
            {
                Code = 0x40, Title = "网络连接中途断开",
                Cause = "连接建立后被中断，常见于 Wi-Fi 不稳定、主机睡眠或安全软件拦截。",
                Steps = new[] { "关闭主机的自动睡眠后再试。", "两台电脑尽量用网线，或换到信号更好的位置。" },
            },
            new PrintError
            {
                Code = 0x6ba, Title = "对方的打印服务没有响应",
                Cause = "主机上的 Print Spooler 没运行，或防火墙拦截了打印用的 RPC 端口。",
                Steps = new[] { "在主机上使用“启动共享打印所需的服务”。", "在主机上使用“放行文件和打印机共享”。" },
                Fixes = new[] { "host.services", "host.firewall" },
            },
            new PrintError
            {
                Code = 0x6d9, Title = "无法共享打印机：防火墙服务没有运行",
                Cause = "Windows 共享打印机时要写入防火墙规则，Windows Defender Firewall 服务被停用就会报这个错误。",
                Steps = new[] { "在主机的“服务”里启动 Windows Defender Firewall，并设为自动。", "回到打印机属性重新勾选共享。" },
            },
            new PrintError
            {
                Code = 0xbcb, Title = "需要下载打印机驱动，但被策略阻止",
                Cause = "2021 年 8 月起，安装打印机驱动默认需要管理员权限（修补 PrintNightmare）。",
                Steps = new[] { "在本机先装好这款打印机的官方驱动，再添加共享打印机。", "或以管理员身份运行本工具后再添加。" },
            },
        };

        /// <summary>支持 “0x0000011b”“11b”“0X11B”“错误代码 0x00000709” 等写法；找不到返回 null。</summary>
        public static PrintError Lookup(string text)
        {
            var code = ParseCode(text);
            return code == null ? null : All.FirstOrDefault(e => e.Code == code);
        }

        public static uint? ParseCode(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var m = Regex.Match(text, @"0x([0-9a-f]{1,8})(?![0-9a-z])", RegexOptions.IgnoreCase);
            if (!m.Success) m = Regex.Match(text.Trim(), @"^([0-9a-f]{1,8})$", RegexOptions.IgnoreCase);
            return m.Success ? uint.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) : (uint?)null;
        }
    }

    /// <summary>解析 “\\电脑名\共享名” 形式的地址。</summary>
    public static class SharePath
    {
        public static bool TryParse(string text, out string host, out string share)
        {
            host = share = null;
            var t = (text ?? "").Trim().Trim('"').Replace('/', '\\').TrimStart('\\');
            if (t.Length == 0) return false;
            var i = t.IndexOf('\\');
            host = (i < 0 ? t : t.Substring(0, i)).Trim();
            share = i < 0 ? "" : t.Substring(i + 1).Trim('\\', ' ');
            // 主机名只允许字母数字、连字符、点、下划线与中文；避免把奇怪的内容传给命令行
            if (!Regex.IsMatch(host, @"^[\w\-.]{1,253}$")) { host = share = null; return false; }
            if (share.IndexOfAny(new[] { '"', '\\', '|', '<', '>', '*', '?' }) >= 0 || share.Any(char.IsControl)) { host = share = null; return false; }
            return true;
        }
    }
}
