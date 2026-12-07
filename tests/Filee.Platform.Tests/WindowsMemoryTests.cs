// Reads Windows physical memory via GlobalMemoryStatusEx for ImageMagick memory-aware parallelism (#2102).

using Filee.Platform.Windows;

namespace Filee.Platform.Tests;

public sealed class WindowsMemoryTests
{
    [Fact]
    public void Reads_available_and_total_physical_memory_on_windows()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Null(ProcessMemory.ReadPhysicalMemory());
            return;
        }

        var memory = ProcessMemory.ReadPhysicalMemory();

        Assert.NotNull(memory);
        Assert.True(memory.Value.TotalBytes > 0);
        Assert.True(memory.Value.AvailableBytes > 0);
        Assert.True(memory.Value.AvailableBytes <= memory.Value.TotalBytes);
    }
}
