namespace Podsvetka;

// Switch only between previously tested, autonomous Fan Control curves.
// Firmware and Fan Control remain responsible for thermal protection.
internal sealed class FanAutomation(int threshold, bool gpuOnly)
{
    internal int Threshold { get; } = threshold is >= 45 and <= 75 ? threshold : throw new ArgumentOutOfRangeException(nameof(threshold));
    internal bool GpuOnly { get; } = gpuOnly;
    internal int Current { get; private set; }
    private long? coolSince;

    internal static bool Valid(float? value) => value is >= 1 and <= 150;

    internal int? Next(float? cpu, float? gpu, long now)
    {
        if (!Valid(gpu) || (!GpuOnly && !Valid(cpu))) throw new InvalidOperationException("Нет показаний температуры.");
        var temp = GpuOnly ? gpu!.Value : Math.Max(cpu!.Value, gpu!.Value);
        if (temp > Threshold - 5) coolSince = null;
        else coolSince ??= now;
        int target = Current switch
        {
            _ when temp >= Threshold => 2,
            0 => 1,
            2 when coolSince.HasValue && now - coolSince.Value >= 20000 => 1,
            _ => Current
        };
        if (Current == target) return null;
        Current = target;
        return target;
    }
}
