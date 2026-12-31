using LibreHardwareMonitor.Hardware;

namespace Podsvetka;

internal sealed partial class Sensors
{
    internal object Read(Computer computer, bool elevated)
    {
        foreach (var hardware in computer.Hardware) Collect(hardware);
        return Snapshot(elevated);
    }

    private void Collect(IHardware hardware)
    {
        try
        {
            hardware.Update();
            foreach (var sensor in hardware.Sensors)
                if (sensor.Value is float value && float.IsFinite(value))
                    Add(sensor.Identifier.ToString(), sensor.Name, sensor.SensorType.ToString(), value, hardware.HardwareType.ToString());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // An inaccessible device must not suppress readings from other devices.
            System.Diagnostics.Debug.WriteLine(ex.Message);
        }
        foreach (var child in hardware.SubHardware) Collect(child);
    }
}
