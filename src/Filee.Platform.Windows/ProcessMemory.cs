// Hands the pages of this process back to Windows once it is idle in the tray, so Task Manager shows what Filee
// really needs instead of what the last conversion touched, and reads free physical memory for image throttling.

using System.Runtime.InteropServices;
using Filee.Core.Platform;

namespace Filee.Platform.Windows;

public static class ProcessMemory
{
    /// <summary>
    /// Removes as many pages as possible from the working set (they come back on use). No-op off Windows; false when
    /// Windows refused.
    /// </summary>
    public static bool TrimWorkingSet() =>
        !OperatingSystem.IsWindows() || NativeMethods.SetProcessWorkingSetSize(NativeMethods.GetCurrentProcess(), -1, -1);

    /// <summary>Free and total physical memory on Windows, or null off Windows or when the call failed.</summary>
    public static PhysicalMemory? ReadPhysicalMemory()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        var status = new NativeMethods.MEMORYSTATUSEX { Length = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>() };
        if (!NativeMethods.GlobalMemoryStatusEx(ref status) || status.TotalPhys == 0)
            return null;
        return new PhysicalMemory(
            (long)Math.Min(status.AvailPhys, (ulong)long.MaxValue),
            (long)Math.Min(status.TotalPhys, (ulong)long.MaxValue));
    }
}
