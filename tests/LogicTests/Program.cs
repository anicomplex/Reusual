using System;
using System.IO;
using System.Linq;
using Reusual.Core;

internal static class Program
{
    private static int _fail, _pass;

    private static void Check(bool cond, string name)
    {
        if (cond) { _pass++; Console.WriteLine("  ok   " + name); }
        else { _fail++; Console.WriteLine("  FAIL " + name); }
    }

    private static int Main(string[] args)
    {
        Console.WriteLine("Json");
        var j = Json.Parse("{\"a\":1,\"b\":[true,false,null],\"c\":{\"d\":\"x\\u4e2d\\n\"},\"e\":-2.5e2}") as System.Collections.Generic.Dictionary<string, object>;
        Check(j != null, "parse object");
        Check(j.Long("a") == 1, "long");
        Check(j.Obj("c").Str("d") == "x中\n", "unicode escape");
        Check(j.Arr("b").Count == 3, "array");
        Check(Math.Abs(Convert.ToDouble(j["e"]) + 250) < 1e-9, "exponent");

        var manifestPath = args.Length > 0 ? args[0] : FindManifest();
        if (manifestPath == null) Console.WriteLine("  skip manifest (drivers/manifest.json not found)");
        else
        {
            var m = Json.Parse(File.ReadAllText(manifestPath)) as System.Collections.Generic.Dictionary<string, object>;
            var pk = m.Arr("packages");
            Check(pk.Count == 2, "manifest has 2 packages");
            var files = pk.Cast<System.Collections.Generic.Dictionary<string, object>>().Sum(p => p.Arr("files").Count);
            Check(files == 249, $"manifest lists 249 files ({files})");
        }

        Console.WriteLine("DriverStoreParser");
        var en = "Microsoft PnP Utility\r\n\r\nPublished Name:     oem12.inf\r\nOriginal Name:      ibtusb.inf\r\nProvider Name:      Intel Corporation\r\nClass Name:         Bluetooth\r\nClass GUID:         {e0cbf06c-cd8b-4647-bb8a-263b43f0f974}\r\nDriver Version:     06/14/2022 22.150.0.6\r\nSigner Name:        Microsoft Windows Hardware Compatibility Publisher\r\n\r\n"
               + "Published Name:     oem3.inf\r\nOriginal Name:      cp1020.inf\r\nProvider Name:      HP\r\nClass Name:         Printers\r\nClass GUID:         {4d36e979-e325-11ce-bfc1-08002be10318}\r\nExtension ID:       {00000000-0000-0000-0000-000000000000}\r\nDriver Version:     12/21/2015 61.180.1.20062\r\nSigner Name:        Microsoft Windows Hardware Compatibility Publisher\r\n\r\n";
        var list = DriverStoreParser.Parse(en);
        Check(list.Count == 2, "english: 2 entries");
        Check(list[0].PublishedName == "oem12.inf" && list[0].ClassKind == Kind.Info, "bluetooth class kind");
        Check(list[1].Version == "12/21/2015 61.180.1.20062", "version after extension id");
        Check(list[1].Signer.StartsWith("Microsoft"), "signer");
        Check(list[1].ClassKind == Kind.Ok, "printer class kind");

        var zh = "Microsoft PnP 工具\r\n\r\n发布名称：     oem7.inf\r\n原始名称：     prnhp001.inf\r\n提供程序名称： HP\r\n类名：         打印机\r\n类 GUID：     {4d36e979-e325-11ce-bfc1-08002be10318}\r\n驱动程序版本： 2015/12/21 61.180.1.20062\r\n签名者姓名：   Microsoft Windows\r\n";
        var zl = DriverStoreParser.Parse(zh);
        Check(zl.Count == 1 && zl[0].OriginalName == "prnhp001.inf", "chinese full-width colon");
        Check(zl.Count == 1 && zl[0].Version == "2015/12/21 61.180.1.20062" && zl[0].ClassKind == Kind.Ok, "chinese date order + class");
        Check(DriverStoreParser.Parse("").Count == 0 && DriverStoreParser.Parse(null).Count == 0, "empty input");

        Console.WriteLine("InfParser");
        var k1 = InfParser.DriverVerKey("DriverVer = 12/21/2015,61.180.1.20062");
        var k2 = InfParser.DriverVerKey("DriverVer=06/21/2006,10.0.19041.1");
        Check(k1[0] == 2015 && k1[1] == 12 && k1[3] == 61 && k1[6] == 20062, "parse driverver");
        Check(Cmp(k1, k2) > 0, "newer date sorts higher");
        Check(InfParser.DriverVerKey("garbage").All(x => x == 0), "garbage → zeros");

        Console.WriteLine("Models");
        Check(PrintJobInfo.FormatBytes(0) != null && PrintJobInfo.FormatBytes(1536).Contains("KB"), "format bytes");

        FeatureTests.Run(Check);

        Console.WriteLine($"\n{_pass} passed, {_fail} failed");
        return _fail == 0 ? 0 : 1;
    }

    private static string FindManifest()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(start);
            for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            {
                var p = Path.Combine(dir.FullName, "drivers", "manifest.json");
                if (File.Exists(p)) return p;
            }
        }
        return null;
    }

    private static int Cmp(long[] a, long[] b)
    {
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++) if (a[i] != b[i]) return a[i].CompareTo(b[i]);
        return 0;
    }
}
