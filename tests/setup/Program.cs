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
