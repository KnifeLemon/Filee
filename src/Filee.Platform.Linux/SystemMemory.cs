// Free and total physical memory on Linux, read from /proc/meminfo (MemAvailable and MemTotal). Parsing is pure so
// it can be tested on any OS.

using System.Globalization;
using Filee.Core.Platform;

namespace Filee.Platform.Linux;

/// <summary>Reads system-wide physical memory availability on Linux.</summary>
public static class SystemMemory
{
    private const string MemInfoFile = "/proc/meminfo";

    /// <summary>Free and total physical memory right now, or null off Linux or when /proc/meminfo cannot be read.</summary>
    public static PhysicalMemory? ReadPhysicalMemory()
    {
        if (!OperatingSystem.IsLinux())
            return null;
        try
        {
            return Parse(File.ReadAllText(MemInfoFile));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Reads <c>MemAvailable</c> and <c>MemTotal</c> from a <c>/proc/meminfo</c> snapshot; null when either is missing.</summary>
    internal static PhysicalMemory? Parse(string meminfo)
    {
        long? total = null, available = null;
        foreach (var line in meminfo.Split('\n', StringSplitOptions.TrimEntries))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0)
                continue;
            var key = line[..colon];
            if (key is not ("MemTotal" or "MemAvailable"))
                continue;
            var parts = line[(colon + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 1 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var value))
                continue;
            var multiplier = parts.Length >= 2 && parts[1] == "kB" ? 1024L : 1L;
            var bytes = value > long.MaxValue / multiplier ? long.MaxValue : value * multiplier;
            if (key == "MemTotal")
                total = bytes;
            else
                available = bytes;
            if (total.HasValue && available.HasValue)
                break;
        }
        if (total is not > 0 || available is not >= 0)
            return null;
        return new PhysicalMemory(Math.Min(available.Value, total.Value), total.Value);
    }
}
