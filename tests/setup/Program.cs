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

var snapshot = new Sensors();
snapshot.Add("/amdcpu/0/temperature/2","Core (Tctl/Tdie)","Temperature",55);
snapshot.Add("/gpu/temperature/0","GPU Core","Temperature",59);
for (int i=0;i<4;i++) snapshot.Add($"/lpc/nct6686d/fan/{i}","System Fan #"+i,"Fan",i==3 ? 0 : 1250);
var live = JsonSerializer.SerializeToElement(snapshot.Snapshot());
string pump = "/lpc/nct6686d/fan/1";
var seed = JsonSerializer.Serialize(new {
    __VERSION__="291", FanControl = new {
        TemperatureSensors = new[] {new {Identifier="/amdcpu/0/temperature/2"},new {Identifier="/gpu/temperature/0"}},
        Controls = Enumerable.Range(0,4).Select(i=>new {
            Identifier=$"/lpc/nct6686d/control/{i}", NickName=i==2?"Pump":"Fan",
            PairedFanSensor=new { Identifier=$"/lpc/nct6686d/fan/{i}" },
            SelectedStart=39, Calibration=new int[][] { [40,600],[50,840],[100,1720] }, Enable=false
        }), FanCurves=new[] {new {Name="Other"}}
    }
});
var presets = new FanPresetBuilder(seed,live,pump);
Check(presets.Channels.Single().Floor==50);
var common = Enumerable.Repeat(
    new {curve=new[]{40,42,58,66,85,100},hyst=5,down=11},4).ToArray();
var drafts = FanPresetBuilder.ParseDrafts(JsonSerializer.Serialize(new {common,individual=new {},selected=""}));
try { FanPresetBuilder.ParseDrafts("{}"); throw new Exception(); } catch(InvalidDataException) {}
var folder=Directory.CreateTempSubdirectory();
try
{
    var generated=presets.Write(folder.FullName,[0],drafts,files=>Check(files.Length==4 && files.All(File.Exists)));
    for (int i=0;i<4;i++)
    {
        var cfg=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(generated[i]))!["FanControl"]!;
        var curves=cfg["FanCurves"]!;
        Check(curves.AsArray().Count==4 && curves[1]!["MaximumCommand"]!.GetValue<int>()==100);
        var points = curves[1]!["Points"]!;
        Check(points[0]!.ToString()==(i==2?"25,70":"25,50"));
        Check(points[2]!.ToString()==(i==2?"45,70":"55,58"));
        Check(points[5]!.ToString()==(i==2?"70,100":"78,100"));
        Check(curves[1]!["HysteresisConfig"]!["ResponseTimeDown"]!.GetValue<int>()==11);
        Check(curves[1]!["HysteresisConfig"]!["HysteresisValueDown"]!.GetValue<int>()==5);
        Check(curves[3]!["Name"]!.ToString()==cfg["Controls"]![0]!["SelectedFanCurve"]!["Name"]!.ToString());
        Check(System.Text.Json.Nodes.JsonNode.DeepEquals(cfg["Controls"]![1],
            System.Text.Json.Nodes.JsonNode.Parse(seed)!["FanControl"]!["Controls"]![1]));
    }
    try { presets.Write(folder.FullName,[0],drafts,_=>throw new IOException()); throw new Exception(); }
    catch(IOException) {}
    Check(folder.GetFiles().Length==4);
    try { presets.Build(0,[1],drafts); throw new Exception(); } catch(InvalidOperationException) {}
}
finally {folder.Delete(true);}
if (args.Length==2)
{
    var sample=new FanPresetBuilder(File.ReadAllText(args[1]),live,pump);
    Check(sample.Channels.Any(c=>c.Index==0));
    sample.Build(1,[0],drafts);
}
Console.WriteLine("Passed four presets, calibrated floors, excluded tachometers, references and rollback.");


var both = new FanPresetBuilder(seed,live,null);
var separate = FanPresetBuilder.ParseDrafts(JsonSerializer.Serialize(new {common, selected=pump,
    individual = new Dictionary<string,object> { [pump] = Enumerable.Repeat(
        new {curve=new[]{50,55,72,78,95,100},hyst=6,down=15},4) }
}));
var pairs = both.Build(0,[0,1],separate)["FanControl"]!["FanCurves"]!;
Check(pairs[1]!["Points"]![2]!.ToString()=="55,58");
Check(pairs[4]!["Points"]![2]!.ToString()=="55,72");
Check(pairs[4]!["HysteresisConfig"]!["ResponseTimeDown"]!.GetValue<int>()==15);
Console.WriteLine("Passed independent curves and hysteresis per tachometer.");

var lowSeed = System.Text.Json.Nodes.JsonNode.Parse(seed)!;
var first = lowSeed["FanControl"]!["Controls"]![0]!;
first["SelectedStart"]=19;
first["SelectedStop"]=15;
first["Calibration"]=JsonSerializer.SerializeToNode(new int[][]{[10,0],[20,450],[25,510],[40,650],[100,1300]});
var low = new FanPresetBuilder(lowSeed.ToJsonString(),live,pump);
Check(low.Channels.Single().Floor==25);
var extended = new FanPresetBuilder.Draft([20,22,25,30,31,34,40,50,73,80,86,100],4,10,
    [25,29,33,40,44,48,55,60,65,69,73,78]);
var graphs = drafts.common.ToArray();
graphs[0]=extended;
var adjusted=FanPresetBuilder.ParseDrafts(JsonSerializer.Serialize(new {common=graphs,individual=new {},selected=""}));
var extraPoints=low.Build(0,[0],adjusted)["FanControl"]!["FanCurves"]![1]!["Points"]!;
Check(extraPoints.AsArray().Count==12 && extraPoints[0]!.ToString()=="25,25" &&
    extraPoints[3]!.ToString()=="40,30" && extraPoints[11]!.ToString()=="78,100");
first["SelectedStart"]=0;
Check(new FanPresetBuilder(lowSeed.ToJsonString(),live,pump).Channels.Single().Floor==40);
graphs[1]=extended;
graphs[2]=new([70,75,78,80,92,95,100],3,6,[25,30,35,45,55,63,70]);
var different=FanPresetBuilder.ParseDrafts(JsonSerializer.Serialize(new {common=graphs,individual=new {},selected=""}));
Check(low.Build(2,[0],different)["FanControl"]!["FanCurves"]![1]!["Points"]!.AsArray().Count==7);
Check(!(extended with {temps=[25,26,33,40,44,48,55,60,65,69,73,78]}).Valid(0));
Check(!(extended with {temps=null}).Valid(0));
Console.WriteLine("Passed extra points, variable game graph and calibrated sub-40% output.");
