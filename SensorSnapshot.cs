namespace Podsvetka;

internal sealed partial class Sensors
{
    private readonly float?[] temps = new float?[4];
    private readonly Dictionary<string, float> metrics = new();
    private readonly List<object> fans = new();

    internal object Snapshot() => new { type = "sensors", temps, fans, metrics, source = "lhm" };

    internal void Add(string id, string name, string type, float value)
    {
        if (type == "Fan")
        {
            if (value >= 0) fans.Add(new { id, name, rpm = value });
            return;
        }
        var key = name.ToLowerInvariant();
        string? field = (type, key) switch
        {
            ("Temperature", "gpu hot spot" or "gpu hotspot") => "gpu_hotspot_c",
            ("Temperature", "gpu memory junction" or "gpu memory") => "gpu_vram_c",
            ("Temperature", _) when key.StartsWith("ccd") || key.StartsWith("cpu ccd") => "cpu_ccd_max_c",
            ("Temperature", "ambient") => "ambient_c",
            ("Power", "cpu package") => "cpu_pkg_w",
            ("Power", "gpu package" or "gpu power" or "gpu board power") => "gpu_pwr_w",
            ("Load", "cpu total") => "cpu_util_pct",
            ("Load", "gpu core") => "gpu_util_pct",
            ("Load", "memory") when id.StartsWith("/ram/") => "ram_util_pct",
            ("Load", "total activity") => "disk_active_pct",
            _ => null
        };
        if (field != null && (!metrics.TryGetValue(field, out float max) || value > max))
            metrics[field] = value;
        if (type != "Temperature") return;
        int index = key switch
        {
            "cpu package" or "core (tctl/tdie)" or "core (tdie)" or "cpu (tctl/tdie)" => 0,
            "gpu core" or "gpu temperature" => 1,
            "vrm" or "vrm mosfet" or "vrm mos temperature" or "vrm mos" or "cpu vrm" or "mos" => 2,
            _ when id.StartsWith("/nvme/") || id.StartsWith("/ssd/") => 3,
            _ => -1
        };
        // Zero from an inaccessible CPU sensor is not a valid idle reading.
        if (index == 0 && value <= 0) return;
        if (index >= 0 && value is >= -40 and <= 150)
            temps[index] = Math.Max(temps[index] ?? value, value);
    }
}
