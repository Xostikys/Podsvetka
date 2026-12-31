using System.Management;

namespace Podsvetka;

internal static class Sensors
{
    // WMI is published by LibreHardwareMonitor.exe. No driver installation or bus access.
    internal static object Read()
    {
        using var search = new ManagementObjectSearcher(@"root\LibreHardwareMonitor",
            "SELECT Identifier, Name, SensorType, Value FROM Sensor WHERE SensorType='Temperature' OR SensorType='Fan' OR SensorType='Power' OR SensorType='Load'");
        search.Options.Timeout = TimeSpan.FromSeconds(2);
        using var rows = search.Get();
        var temps = new float?[4];
        var metrics = new Dictionary<string, float>();
        var fans = new List<object>();
        foreach (ManagementObject row in rows)
        {
            using (row)
            {
                if (row["Value"] is not float value || !float.IsFinite(value)) continue;
                string id = row["Identifier"]?.ToString() ?? "";
                string name = row["Name"]?.ToString() ?? id;
                if (row["SensorType"]?.ToString() == "Fan")
                {
                    if (value >= 0) fans.Add(new { id, name, rpm = value });
                    continue;
                }
                var key = name.ToLowerInvariant();
                string type = row["SensorType"]?.ToString() ?? "";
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
                if (type != "Temperature") continue;
                int index = key switch
                {
                    "cpu package" or "core (tctl/tdie)" or "cpu (tctl/tdie)" => 0,
                    "gpu core" or "gpu temperature" => 1,
                    "vrm" or "vrm mos" or "cpu vrm" or "mos" => 2,
                    _ when id.StartsWith("/nvme/") || id.StartsWith("/ssd/") => 3,
                    _ => -1
                };
                if (index >= 0 && value is >= -40 and <= 150)
                    temps[index] = Math.Max(temps[index] ?? value, value);
            }
        }
        return new { type = "sensors", temps, fans, metrics };
    }
}
