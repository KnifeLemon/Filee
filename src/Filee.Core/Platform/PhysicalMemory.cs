// Snapshot of the computer's physical memory, used to hold back new ImageMagick conversions while free RAM is low.

namespace Filee.Core.Platform;

/// <summary>A snapshot of the computer's physical memory.</summary>
/// <param name="AvailableBytes">Physical memory free for new work without swapping.</param>
/// <param name="TotalBytes">Total physical memory installed.</param>
public readonly record struct PhysicalMemory(long AvailableBytes, long TotalBytes);
