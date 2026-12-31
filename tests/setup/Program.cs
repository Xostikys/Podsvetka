using Podsvetka;
using System.Text.Json;
using System.Security.Cryptography;

static void Check(bool ok)
{
    if (!ok) throw new Exception("Test failed");
}

var catalog = Dependency.Catalog;
Check(catalog.Select(p=>p.Id).SequenceEqual(["web","vc","pawn","rgb","fan"]));
foreach (var p in catalog)
{
    Uri url = new(p.Url);
    Check(url.Scheme == "https" && url.Host is "github.com" or "msedge.sf.dl.delivery.mp.microsoft.com" or "download.visualstudio.microsoft.com");
    Check(Convert.FromHexString(p.Sha256).Length == 32);
    if (args.Length == 1 && File.Exists(Path.Combine(args[0], p.Id)))
    {
        using var sample = File.OpenRead(Path.Combine(args[0], p.Id));
        await p.Verify(sample, default);
        Console.WriteLine(p.Id+" publisher hash verified");
    }
}
var data = "Test payload"u8.ToArray();
var fixture = catalog[0] with { Sha256 = Convert.ToHexString(SHA256.HashData(data)) };
await fixture.Verify(new MemoryStream(data), default);
data[0] ^= 1;
try
{
    await fixture.Verify(new MemoryStream(data), default);
    throw new Exception("Changed installer accepted");
}
catch (InvalidDataException) { }
var sensors = new Sensors();
sensors.Add("/amdcpu/0/temperature/0","Core (Tctl/Tdie)","Temperature",0);
Check(JsonSerializer.SerializeToElement(sensors.Snapshot()).GetProperty("temps")[0].ValueKind==JsonValueKind.Null);
sensors.Add("/amdcpu/0/temperature/0","Core (Tctl/Tdie)","Temperature",47.5f);
sensors.Add("/gpu-nvidia/0/temperature/0","GPU Core","Temperature",49);
sensors.Add("/nvme/0/temperature/0","Composite","Temperature",44);
sensors.Add("/lpc/0/fan/0","Fan 1","Fan",750);
var output=JsonSerializer.SerializeToElement(sensors.Snapshot());
Check(output.GetProperty("temps").GetRawText()=="[47.5,49,null,44]");
Check(output.GetProperty("fans")[0].GetProperty("rpm").GetInt32()==750);
Console.WriteLine("Passed component catalog, installer integrity, CPU/GPU/NVMe and fan mapping.");
var extra = new Sensors();
extra.Add("/cpu","Core (Tctl)","Temperature",0.125f);
extra.Add("/board","System 1","Temperature",36,"SuperIO");
extra.Add("/hdd/0","Temperature","Temperature",44,"Storage");
var fallback = JsonSerializer.SerializeToElement(extra.Snapshot());
Check(fallback.GetProperty("temps").GetRawText()=="[null,null,null,null]");
Check(fallback.GetProperty("board").GetInt32()==36 && fallback.GetProperty("drive").GetInt32()==44);
var auto = new FanAutomation(65,false);
Check(auto.Next(55,40,0)==1 && auto.Next(65,40,1000)==2);
Check(auto.Next(59,50,2000)==null && auto.Next(62,50,21000)==null);
Check(auto.Next(60,55,22000)==null && auto.Next(59,55,41999)==null);
Check(auto.Next(60,55,42000)==1 && auto.Next(60,81,43000)==2);
Check(!FanAutomation.Valid(null) && !FanAutomation.Valid(0) && !FanAutomation.Valid(float.NaN));
Check(new FanAutomation(65,true).Next(null,69,0)==2);
Console.WriteLine("Passed temperature fallbacks, fan thresholds, hysteresis, cooldown and GPU-only mode.");
