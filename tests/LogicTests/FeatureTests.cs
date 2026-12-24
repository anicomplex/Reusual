using System;
using System.Collections.Generic;
using System.Linq;
using Reusual.Core;

/// <summary>撤销台账、规律分析、守护判断、错误代码、命令行、命令面板的逻辑测试。</summary>
internal static class FeatureTests
{
    private static Action<bool, string> _check;
    private static void Check(bool ok, string name) => _check(ok, name);

    public static void Run(Action<bool, string> check)
    {
        _check = check;
        JsonWrite(); Journal(); Patterns(); Guard(); Errors(); Cli(); Palette(); Parsers();
    }

    private static void JsonWrite()
    {
        Console.WriteLine("Json.Write");
        var src = new Dictionary<string, object> { ["路径"] = "C:\\a \"b\"\n\t\u0001", ["n"] = 1.5, ["b"] = true, ["z"] = null, ["l"] = new object[] { 1, "二" } };
        var text = Json.Write(src);
        Check(!text.Contains("\n"), "single line");
        var back = (Dictionary<string, object>)Json.Parse(text);
        Check(back.Str("路径") == "C:\\a \"b\"\n\t\u0001", "string round-trip with escapes");
        Check((double)back["n"] == 1.5 && (bool)back["b"] && back["z"] == null && back.Arr("l").Count == 2, "number/bool/null/array round-trip");
    }

    private static ChangeRecord Rec(string kind, string target, Dictionary<string, string> old = null, Dictionary<string, string> neu = null)
        => new ChangeRecord { Kind = kind, Target = target, Title = "t", Module = "m", Old = old ?? new Dictionary<string, string>(), New = neu ?? new Dictionary<string, string>() };
    private static Dictionary<string, string> D(params string[] kv)
    {
        var d = new Dictionary<string, string>();
        for (int i = 0; i < kv.Length; i += 2) d[kv[i]] = kv[i + 1];
        return d;
    }

    private static void Journal()
    {
        Console.WriteLine("ChangeRecord / JournalRules");
        const string scheme = "381b4222-f694-41f0-9685-ff5bb260df2e";
        var a = Rec(ChangeKind.UsbPower, scheme, D("ac", "1", "dc", "1"), D("ac", "0", "dc", "0"));
        var b = Rec(ChangeKind.ServiceStart, "bthserv", D("start", "Disabled"), D("start", "Manual"));
        var lines = new List<string> { a.ToJson(), "坏行 {", "", b.ToJson(), "{\"undo\":\"" + a.Id + "\",\"time\":\"2026-12-01T10:00:00\"}", a.ToJson() };
        var list = ChangeRecord.Replay(lines);
        Check(list.Count == 2, "replay skips broken and duplicate lines");
        Check(list[0].Undone && !list[0].CanUndo && !list[1].Undone && list[1].CanUndo, "undo line marks only its record");
        Check(Math.Abs((list[1].Time - b.Time).TotalMilliseconds) < 1, "time round-trip");
        Check(b.DiffText == "启动类型 禁用 → 手动", "diff text: " + b.DiffText);

        Check(JournalRules.Validate(Rec(ChangeKind.ServiceStart, "WinDefend", D("start", "Disabled"))) != null, "reject service outside whitelist");
        Check(JournalRules.Validate(Rec(ChangeKind.ServiceStart, "Spooler", D("start", "auto & calc"))) != null, "reject forged start type");
        Check(JournalRules.Validate(Rec(ChangeKind.RegDword, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run|x", D("value", "1"))) != null, "reject registry value outside whitelist");
        Check(JournalRules.Validate(Rec(ChangeKind.RegDword, JournalRules.RegPrint, D("value", ChangeRecord.Absent))) == null, "accept absent old value");
        Check(JournalRules.Validate(Rec(ChangeKind.RegDword, JournalRules.RegPrint)) != null, "reject missing old value");
        Check(JournalRules.Validate(Rec(ChangeKind.DriverDelete, "oem3.inf", D("folder", @"..\..\evil"))) != null, "reject driver folder traversal");
        Check(JournalRules.Validate(Rec(ChangeKind.DriverDelete, "oem3.inf", D("folder", "oem3-20261201-101112"))) == null, "accept exported driver folder");
        Check(JournalRules.Validate(Rec(ChangeKind.PrinterProp, "HP", D("EnableBIDI", "True"))) == null, "accept printer property");
        Check(JournalRules.Validate(Rec(ChangeKind.PrinterProp, "HP\"; calc", D("EnableBIDI", "True"))) != null, "reject quote in printer name");
        Check(JournalRules.Validate(Rec(ChangeKind.PrinterProp, "HP", D("PrintProcessor", "a'; calc"))) != null, "reject forged print processor");
        Check(JournalRules.Validate(Rec(ChangeKind.UsbPower, scheme, D("ac", "1"))) != null, "reject incomplete power values");
        Check(JournalRules.Validate(Rec(ChangeKind.Firewall, "", null, D("rules", "FPS-SMB-In-TCP;FPS-ICMP4-ERQ-In"))) == null, "accept firewall rule names");
        Check(JournalRules.Validate(Rec(ChangeKind.Firewall, "", null, D("rules", "a' ; calc"))) != null, "reject forged firewall rule");
        Check(!Rec(ChangeKind.Info, "x").CanUndo, "info entries cannot be undone");
    }

    private static readonly DateTime T0 = new DateTime(2026, 12, 1, 8, 0, 0);
    private static TimelineEvent Ev(double hours, string type, string module = "系统", string title = "x", bool exact = true)
        => new TimelineEvent { Time = T0.AddHours(hours), Type = type, Module = module, Title = title, Exact = exact };

    private static void Patterns()
    {
        Console.WriteLine("PatternAnalyzer");
        var now = T0.AddDays(20);
        Check(PatternAnalyzer.Analyze(new TimelineEvent[0], now).Single().Code == "none", "no data → says so");

        // 每天唤醒一次；5 次故障中 4 次紧跟唤醒
        var ev = new List<TimelineEvent>();
        for (int d = 0; d < 20; d++) { ev.Add(Ev(d * 24, EventType.Wake)); ev.Add(Ev(d * 24 + 0.01, EventType.Wake)); }
        foreach (var d in new[] { 2, 5, 9, 14 }) ev.Add(Ev(d * 24 + 0.05, EventType.Fault, "蓝牙"));
        ev.Add(Ev(7 * 24 + 6, EventType.Fault, "蓝牙"));
        var r = PatternAnalyzer.Analyze(ev, now);
        var w = r.FirstOrDefault(x => x.Code == "wake");
        Check(w != null && w.Module == "蓝牙", "finds wake pattern");
        Check(w != null && w.Detail.Contains("5 次故障中有 4 次") && w.Detail.Contains("唤醒 20 次"), "states the evidence, merges double wake logs");

        // 同样的故障，但时间不准（手动体检发现）→ 不下结论
        var fuzzy = ev.Select(e => new TimelineEvent { Time = e.Time, Type = e.Type, Module = e.Module, Exact = e.Type != EventType.Fault }).ToList();
        Check(PatternAnalyzer.Analyze(fuzzy, now).All(x => x.Code == "none"), "ignores faults without exact time");

        // 唤醒极其频繁，几乎任何时刻都在唤醒后 10 分钟内 → 不算规律
        var busy = new List<TimelineEvent>();
        for (int i = 0; i < 24 * 5; i++) busy.Add(Ev(i * 0.2, EventType.Wake));
        foreach (var h in new[] { 3.05, 7.05, 11.05, 15.05 }) busy.Add(Ev(h, EventType.Fault, "蓝牙"));
        Check(PatternAnalyzer.Analyze(busy, T0.AddHours(24)).All(x => x.Code != "wake"), "no false wake pattern when always near a wake");

        // 更新之后才开始出问题
        var up = new List<TimelineEvent> { Ev(0, EventType.Boot), Ev(24 * 10, EventType.Update, title: "KB5000001") };
        foreach (var h in new[] { 24 * 11 + 3, 24 * 12 + 9, 24 * 13 + 1 }) up.Add(Ev(h, EventType.Fault, "打印机"));
        var u = PatternAnalyzer.Analyze(up, now).FirstOrDefault(x => x.Code == "update");
        Check(u != null && u.Detail.Contains("KB5000001") && u.Detail.Contains("不代表"), "finds update pattern and hedges causation");
        up.Add(Ev(24 * 4, EventType.Fault, "打印机"));
        Check(PatternAnalyzer.Analyze(up, now).All(x => x.Code != "update"), "no update pattern if it already failed before");

        var rel = new List<TimelineEvent>();
        foreach (var d in new[] { 1, 6, 11 }) { rel.Add(Ev(d * 24, EventType.Repair, "蓝牙")); rel.Add(Ev(d * 24 + 8, EventType.Fault, "蓝牙")); }
        Check(PatternAnalyzer.Analyze(rel, now).Any(x => x.Code == "relapse"), "finds quick relapse after repair");

        var line = Ev(1, EventType.Fault, "蓝牙").ToJson();
        var back = TimelineEvent.FromJson(line);
        Check(back != null && back.Exact && back.Module == "蓝牙" && TimelineEvent.FromJson("{bad") == null, "event json round-trip");
    }

    private static void Guard()
    {
        Console.WriteLine("GuardEngine");
        var t = T0;
        GuardSample S(RadioState radio, string spooler = "Running", List<GuardJob> jobs = null, List<GuardBattery> bat = null)
        { t = t.AddSeconds(20); return new GuardSample { Now = t, Radio = radio, Spooler = spooler, Jobs = jobs, Batteries = bat }; }

        var g = new GuardEngine();
        Check(g.Observe(S(RadioState.None)).Count == 0 && g.Observe(S(RadioState.None)).Count == 0 && g.Observe(S(RadioState.None)).Count == 0, "PC without bluetooth: silent");

        g = new GuardEngine();
        g.Observe(S(RadioState.Ok));
        Check(g.Observe(S(RadioState.None)).Count == 0, "one bad round is not an alert");
        var a = g.Observe(S(RadioState.None));
        Check(a.Count == 1 && a[0].Code == "bt.drop" && a[0].FixAction == "bt.repair", "second bad round alerts");
        Check(g.Observe(S(RadioState.None)).Count == 0, "alerts once per drop");
        a = g.Observe(S(RadioState.Ok));
        Check(a.Count == 1 && a[0].Recovered, "recovery recorded");
        g.Observe(S(RadioState.Off)); g.Observe(S(RadioState.Off));
        Check(g.Observe(S(RadioState.Off)).Count == 0, "user turned bluetooth off: silent");
        g.OnResume(t);
        Check(g.Observe(S(RadioState.None)).Count == 0 && g.Observe(S(RadioState.None)).Count == 0, "grace period after resume");
        g.Observe(S(RadioState.None));
        Check(g.Observe(S(RadioState.None)).Count == 1, "still missing after the grace period: alerts");

        g = new GuardEngine();
        g.Observe(S(RadioState.Ok)); g.Observe(S(RadioState.Ok, "Stopped"));
        a = g.Observe(S(RadioState.Ok, "Stopped"));
        Check(a.Count == 1 && a[0].Code == "pr.spooler", "spooler stop alerts");
        g = new GuardEngine();
        g.Observe(S(RadioState.Ok, "Disabled"));
        Check(g.Observe(S(RadioState.Ok, "Disabled")).Count == 0, "deliberately disabled spooler: silent");
        g = new GuardEngine();
        g.Observe(S(RadioState.Ok, "Stopped")); g.ResetDebounce();
        Check(g.Observe(S(RadioState.Ok, "Stopped")).Count == 0, "own repair does not trigger alerts");

        List<GuardJob> J(int pages, bool err = false, bool paused = false) => new List<GuardJob> { new GuardJob { Printer = "HP", JobId = 3, Document = "a.pdf", PagesPrinted = pages, HasError = err, Paused = paused } };
        g = new GuardEngine();
        g.Observe(S(RadioState.Ok, jobs: J(0))); t = t.AddMinutes(4);
        Check(g.Observe(S(RadioState.Ok, jobs: J(1))).Count == 0, "progress resets the stuck timer"); t = t.AddMinutes(4);
        Check(g.Observe(S(RadioState.Ok, jobs: J(1))).Count == 0, "not stuck yet"); t = t.AddMinutes(2);
        a = g.Observe(S(RadioState.Ok, jobs: J(1)));
        Check(a.Count == 1 && a[0].Code == "pr.stuck" && a[0].Target == "HP", "stuck job alerts");
        Check(g.Observe(S(RadioState.Ok, jobs: J(1))).Count == 0, "stuck job alerts once");
        g = new GuardEngine();
        g.Observe(S(RadioState.Ok, jobs: J(0, paused: true))); t = t.AddMinutes(30);
        Check(g.Observe(S(RadioState.Ok, jobs: J(0, paused: true))).Count == 0, "paused job: silent");

        List<GuardBattery> B(int p, bool on = true) => new List<GuardBattery> { new GuardBattery { Key = "k", Name = "耳机", Percent = p, Connected = on } };
        g = new GuardEngine();
        Check(g.Observe(S(RadioState.Ok, bat: B(15, false))).Count == 0, "disconnected device: stale battery ignored");
        Check(g.Observe(S(RadioState.Ok, bat: B(15))).Count == 1 && g.Observe(S(RadioState.Ok, bat: B(14))).Count == 0, "low battery alerts once");
        g.Observe(S(RadioState.Ok, bat: B(80)));
        Check(g.Observe(S(RadioState.Ok, bat: B(20))).Count == 1, "alerts again after recharge");
    }

    private static void Errors()
    {
        Console.WriteLine("PrintErrorCatalog / SharePath");
        Check(PrintErrorCatalog.Lookup("操作失败，错误为 0x0000011b。")?.Code == 0x11b, "code inside a sentence");
        Check(PrintErrorCatalog.Lookup("11B")?.Code == 0x11b && PrintErrorCatalog.Lookup("0X00000709")?.Code == 0x709, "short and upper-case forms");
        Check(PrintErrorCatalog.Lookup("0x12345") == null && PrintErrorCatalog.Lookup("") == null && PrintErrorCatalog.Lookup(null) == null, "unknown or empty");
        Check(PrintErrorCatalog.All.Select(e => e.Code).Distinct().Count() == PrintErrorCatalog.All.Count, "codes unique");
        Check(PrintErrorCatalog.Lookup("0x709").Fixes.First() == "host.firewall", "0x709 recommends the safe fix first");
        Check(SharePath.TryParse(@"\\DESKTOP-1\HP LaserJet", out var h, out var s) && h == "DESKTOP-1" && s == "HP LaserJet", "parse share");
        Check(SharePath.TryParse("192.168.1.5", out h, out s) && h == "192.168.1.5" && s == "", "host only");
        Check(!SharePath.TryParse(@"\\a&calc\x", out _, out _) && !SharePath.TryParse("\\\\pc\\x\" /y", out _, out _) && !SharePath.TryParse("", out _, out _), "reject injection");
    }

    private static void Cli()
    {
        Console.WriteLine("CliOptions");
        CliOptions P(params string[] a) => CliOptions.Parse(a);
        Check(P().Mode == RunMode.Gui && P("--tray").Tray && P("--page=printers").Page == "printers", "gui options");
        Check(P("--check", "--json").Mode == RunMode.Check && P("--check", "--json").Json, "check json");
        Check(P("--fix").FixTarget == "all" && P("--fix=Bluetooth").FixTarget == "bluetooth", "fix target");
        Check(P("--fix=printer", "--printer=HP LaserJet").Printer == "HP LaserJet", "printer name");
        Check(P("--fix=everything").Mode == RunMode.Invalid && P("--chek").Error.Contains("--chek"), "typos are errors, not a silent GUI");
        Check(P("--check", "--fix").Mode == RunMode.Invalid && P("--check", "--printer=x").Mode == RunMode.Invalid, "conflicting options");
        Check(P("--shots=x", "--demo", "--shots-theme=dark").ShotsTheme == "dark" && P("--shots=x", "--shots-theme=blue").Mode == RunMode.Invalid && P("--demo").Mode == RunMode.Invalid, "screenshot options");
        Check(P("--takeover", "--page=printers", "--run=pr.spooler").AutoRun == "pr.spooler", "elevated relaunch options");
        Check(P("/?").Mode == RunMode.Help && P("/check").Mode == RunMode.Check, "windows style switches");
    }

    private static void Palette()
    {
        Console.WriteLine("PaletteMatcher");
        const string t = "清空打印队列", k = "qkdydl qdl 取消任务 cancel queue";
        Check(PaletteMatcher.Score("清队列", t, k) > 0, "清队列 matches by skipping characters");
        Check(PaletteMatcher.Score("qdl", t, k) > 0 && PaletteMatcher.Score("QUEUE", t, k) > 0, "pinyin initials and english");
        Check(PaletteMatcher.Score("蓝牙", t, k) == 0, "no false match");
        Check(PaletteMatcher.Score("清空", t, k) > PaletteMatcher.Score("清队列", t, k), "prefix ranks above skip match");
        Check(PaletteMatcher.Score("", t, k) > 0, "empty query lists everything");
    }

    private static void Parsers()
    {
        Console.WriteLine("PowerCfgParser / BluetoothId");
        const string zh = "电源方案 GUID: 381b4222-f694-41f0-9685-ff5bb260df2e  (平衡)\r\n  子组 GUID: 2a737441-1930-4402-8d77-b2bebba308a3  (USB 设置)\r\n    可能的设置索引: 000\r\n    当前交流电源设置索引: 0x00000001\r\n    当前直流电源设置索引: 0x00000000\r\n";
        Check(PowerCfgParser.SchemeGuid(zh) == "381b4222-f694-41f0-9685-ff5bb260df2e", "scheme guid");
        Check(PowerCfgParser.AcDc(zh) is (1, 0), "ac/dc values");
        Check(PowerCfgParser.AcDc("nothing") == null && PowerCfgParser.SchemeGuid(null) == null, "missing values");
        Check(BluetoothId.Address(@"BTHENUM\DEV_88C9E8AABBCC\7&1A2B3C&0&BLUETOOTHDEVICE_88C9E8AABBCC") == "88C9E8AABBCC", "classic device");
        Check(BluetoothId.Address(@"BTHENUM\{0000111E-0000-1000-8000-00805F9B34FB}_VID&0001009E_PID&4066\7&1A2B3C&0&88C9E8AABBCC_C00000000") == "88C9E8AABBCC", "hands-free service node");
        Check(BluetoothId.Address(@"BTHLE\DEV_D0E1F2A3B4C5\8&2C&0&D0E1F2A3B4C5") == "D0E1F2A3B4C5", "low energy device");
        Check(BluetoothId.Address(@"USB\VID_8087&PID_0029\5&1") == null, "adapter is not a paired device");
    }
}
