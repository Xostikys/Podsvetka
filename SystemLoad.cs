using System.Runtime.InteropServices;

namespace Podsvetka;

// Windows counters remain available when no third-party sensor provider is installed.
internal sealed class SystemLoad
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Size, Load;
        public ulong Physical, Free, Commit, CommitFree, Virtual, VirtualFree, ExtendedFree;
    }
    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    private ulong lastIdle, lastTotal;
    internal object Read()
    {
        int? cpu = null;
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            ulong total = kernel + user; // kernel includes idle time
            if (lastTotal != 0 && total > lastTotal && idle >= lastIdle)
                cpu = (int)Math.Clamp(Math.Round(100 - 100.0 * (idle - lastIdle) / (total - lastTotal)), 0, 100);
            lastTotal = total;
            lastIdle = idle;
        }
        var status = new MemoryStatus { Size = (uint)Marshal.SizeOf<MemoryStatus>() };
        uint? ram = GlobalMemoryStatusEx(ref status) ? status.Load : null;
        return new { type = "load", cpu, ram };
    }
}
