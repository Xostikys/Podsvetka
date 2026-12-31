using System.Text.Json;
using System.Text.Json.Nodes;

namespace Podsvetka;

// V260–291 use named curve references and a separate, calibrated control list.
internal sealed class FanPresetBuilder
{
    internal record Channel(int Index, string Id, string Fan, string Label, int Floor);
    private readonly JsonObject source;
    private readonly string[] sources;
    internal List<Channel> Channels { get; } = [];
    internal static readonly string[] Names = ["Quiet", "Balance", "Games", "Night"];

    private static bool Pump(string text) => new[] { "pump", "aio", "помп", "насос", "сжо" }
        .Any(key => text.Contains(key, StringComparison.OrdinalIgnoreCase));

    internal FanPresetBuilder(string json, JsonElement readings, string? pump)
    {
        source = JsonNode.Parse(json)?.AsObject() ?? throw new InvalidDataException();
        if (!int.TryParse(source["__VERSION__"]?.ToString(), out var version) || version is < 260 or > 291 ||
            source["FanControl"] is not JsonObject config || config["Controls"] is not JsonArray controls ||
            config["FanCurves"] is not JsonArray curves || config["TemperatureSensors"] is not JsonArray temps ||
            curves.Any(c => c?["Name"]?.ToString().StartsWith("Podsvetka-", StringComparison.OrdinalIgnoreCase) == true))
            throw new InvalidDataException("Нужна исходная конфигурация Fan Control 260–291.");

        var live = readings.GetProperty("temperatures").EnumerateArray().Where(t =>
            t.GetProperty("value").GetSingle() is >= 1 and <= 150 &&
            temps.Count(s => s?["Identifier"]?.ToString() == t.GetProperty("id").GetString()) == 1).ToArray();
        string? Sensor(bool cpu) => live.Where(t => cpu
            ? t.GetProperty("name").GetString()?.ToLowerInvariant() is "cpu package" or "core (tctl/tdie)" or "core (tdie)" or "cpu (tctl/tdie)"
            : t.GetProperty("name").GetString()?.ToLowerInvariant() is "gpu core" or "gpu temperature")
            .Select(t => t.GetProperty("id").GetString()).SingleOrDefault();
        var cpuId = Sensor(true) ?? throw new InvalidDataException("Нет общего датчика CPU. Проверьте расширенный доступ и датчики Fan Control.");
        sources = Sensor(false) is string gpuId ? [cpuId, gpuId] : [cpuId];

        var fans = readings.GetProperty("fans").EnumerateArray().ToArray();
        for (int i = 0; i < controls.Count; i++)
        {
            if (controls[i] is not JsonObject c || c["Identifier"]?.GetValue<string>() is not string id ||
                !id.StartsWith("/lpc/") || !id.Contains("/control/") ||
                c["PairedFanSensor"]?["Identifier"]?.GetValue<string>() is not string fan ||
                !fan.StartsWith(id.Split("/control/")[0]+"/fan/") || fan == pump ||
                c["PairedFanSensor"]?["Mode"]?.ToString() is "2" or "None" ||
                controls.Count(x => x?["Identifier"]?.ToString() == id) != 1 ||
                controls.Count(x => x?["PairedFanSensor"]?["Identifier"]?.ToString() == fan) != 1 ||
                c["ForceApply"]?.GetValue<bool>() == true || c["ManualControl"]?.GetValue<bool>() == true ||
                (c["MaximumPercent"]?.GetValue<int>() ?? 100) != 100 ||
                c["Calibration"] is not JsonArray samples) continue;
            var current = fans.Where(f => f.GetProperty("id").GetString() == fan).ToArray();
            if (current.Length != 1 || current[0].GetProperty("rpm").GetSingle() <= 0) continue;
            var label = $"{c["NickName"]} · {current[0].GetProperty("name")} · {current[0].GetProperty("rpm")} RPM";
            if (Pump(label) || (config["FanSensors"] is JsonArray sensors &&
                sensors.Any(s => s?["Identifier"]?.ToString() == fan && Pump(s["NickName"]?.ToString() ?? "")))) continue;
            var lower = Math.Max(40, Math.Max(c["MinimumPercent"]?.GetValue<int>() ?? 0,
                Math.Max(c["SelectedStop"]?.GetValue<int>() ?? 0, c["SelectedStart"]?.GetValue<int>() ?? 0) + 5));
            var points = samples.OfType<JsonArray>().Where(p => p.Count == 2 && p[1]?.GetValue<double>() > 0)
                .Select(p => p[0]!.GetValue<double>()).ToArray();
            if (!points.Contains(100)) continue;
            int floor = (int)Math.Ceiling(points.Where(v => v >= lower && v <= 85).DefaultIfEmpty(101).Min());
            if (floor <= 85) Channels.Add(new(i,id,fan,label,floor));
        }
    }

    internal string SensorLabel => sources.Length == 2 ? "максимум CPU и GPU" : "CPU";

    internal record Draft(int[] curve, int hyst, int down);

    internal record DraftSet(Draft[] common, Dictionary<string,Draft[]> individual, string selected)
    {
        internal Draft[] For(string id) => individual.GetValueOrDefault(id) ?? common;
    }

    internal static DraftSet ParseDrafts(string json)
    {
        var set = JsonSerializer.Deserialize<DraftSet>(json);
        static bool Valid(Draft[] drafts) => drafts is {Length: 4} && drafts.All(d => d?.curve is {Length: 6} &&
            d.hyst is >= 0 and <= 8 && d.down is >= 0 and <= 20 && d.curve[0] >= 40 &&
            d.curve[4] >= 85 && d.curve[5] == 100 && d.curve.SequenceEqual(d.curve.Order()));
        if (set?.individual == null || set.selected == null || !Valid(set.common) ||
            set.individual.Any(item => !item.Key.StartsWith("/lpc/") || !Valid(item.Value)))
            throw new InvalidDataException("Проверьте точки и задержки кривых.");
        return set;
    }

    internal JsonObject Build(int profile, int[] selected, DraftSet drafts)
    {
        if (selected.Length == 0 || !selected.Distinct().Order().SequenceEqual(selected.Order()))
            throw new InvalidDataException();
        var root = source.DeepClone().AsObject();
        var cfg = root["FanControl"]!;
        var curves = cfg["FanCurves"]!.AsArray();
        int[] minimum = [40, 50, 70, 40];
        int[] temperatures = profile == 2 ? [25,35,45,55,63,70] : [25,40,55,65,73,78];
        foreach (int i in selected)
        {
            var channel = Channels.Single(x => x.Index == i);
            var profiles = drafts.For(channel.Fan);
            var draft = profiles[profile];
            var control = cfg["Controls"]![i]!;
            var name = $"Podsvetka-{Names[profile]}-{i}";
            int floor = Math.Min(100, Math.Max(minimum[profile], channel.Floor + (profile == 2 ? 10 : 0)));
            var targets = draft.curve.Select((v,k) => Math.Max(floor, profile == 2
                ? Math.Max(v,profiles[1].curve[k]) : v)).ToArray();
            foreach (var sensor in sources)
                curves.Add(new JsonObject {
                    ["Name"] = name + (sensor == sources[0] ? "-CPU" : "-GPU"),
                    ["CommandMode"] = 0, ["IsHidden"] = false,
                    ["Points"] = JsonSerializer.SerializeToNode(temperatures.Select((t,k) => $"{t},{targets[k]}")),
                    ["MinimumTemperature"] = 20, ["MaximumTemperature"] = 100, ["MaximumCommand"] = 100,
                    ["SelectedTempSource"] = new JsonObject { ["Identifier"] = sensor },
                    ["HysteresisConfig"] = new JsonObject {
                        ["ResponseTimeUp"] = 0, ["ResponseTimeDown"] = draft.down,
                        ["HysteresisValueUp"] = 0, ["HysteresisValueDown"] = draft.hyst,
                        ["IgnoreHysteresisAtLimits"] = true
                    }
                });
            if (sources.Length == 2)
                curves.Add(new JsonObject {
                    ["Name"] = name, ["CommandMode"] = 0, ["IsHidden"] = false, ["SelectedMixFunction"] = 0,
                    ["SelectedFanCurves"] = new JsonArray(new JsonObject { ["Name"] = name+"-CPU" },
                        new JsonObject { ["Name"] = name+"-GPU" })
                });
            control["SelectedFanCurve"] = new JsonObject { ["Name"] = sources.Length == 2 ? name : name+"-CPU" };
            control["SelectedOffset"] = 0;
            control["MinimumPercent"] = floor;
            control["Enable"] = true;
        }
        return root;
    }

    internal string[] Write(string folder, int[] selected, DraftSet drafts, Action<string[]> bind)
    {
        var prefix = "Podsvetka-" + Guid.NewGuid().ToString("N")[..10] + "-";
        var created = new List<string>();
        try
        {
            for (int i = 0; i < Names.Length; i++)
            {
                string path = Path.Combine(folder, prefix + Names[i] + ".json");
                using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                created.Add(path);
                JsonSerializer.Serialize(file, Build(i,selected,drafts));
            }
            bind(created.ToArray());
            return created.ToArray();
        }
        catch
        {
            foreach (var path in created) File.Delete(path);
            throw;
        }
    }
}
