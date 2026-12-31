namespace Podsvetka;

internal sealed partial class Sensors
{
    private readonly float?[] temps = new float?[4];
    private readonly Dictionary<string, float> metrics = new();
    private readonly List<object> fans = new();

    private readonly List<object> temperatures = new();
    private float? board;
    private float? drive;

    internal object Snapshot(bool elevated = false) => new
    {
        type = "sensors", temps, fans, metrics, temperatures, elevated, board, drive, source = "lhm"
    };

    internal void Add(string id, string name, string type, float value, string hardware = "")
    {
        if (!float.IsFinite(value)) return;
        if (type == "Temperature")
        {
            if (value is < 1 or > 150) return;
            temperatures.Add(new { id, name, value });
        }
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
        if (hardware == "Storage") drive = Math.Max(drive ?? value, value);
        if (hardware is "Motherboard" or "SuperIO" or "EmbeddedController" &&
            key is "motherboard" or "system" or "system 1" or "mainboard")
            board = Math.Max(board ?? value, value);
        int index = key switch
        {
            "cpu package" or "core (tctl/tdie)" or "core (tdie)" or "core (tctl)" or "cpu (tdie)" or "cpu package (node 0)" or "cpu (tctl/tdie)" => 0,
            "gpu core" or "gpu temperature" => 1,
            "vrm" or "vrm mosfet" or "vrm mos temperature" or "vrm mos" or "cpu vrm" or "vrm mosfet temperature" or "vrm mosfet #1" or "mos" => 2,
            _ when id.StartsWith("/nvme/") || id.StartsWith("/ssd/") => 3,
            _ => -1
        };
        if (index >= 0)
            temps[index] = Math.Max(temps[index] ?? value, value);
    }
}
