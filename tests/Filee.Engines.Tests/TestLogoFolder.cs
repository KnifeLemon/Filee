// Watermark logos (#2093) are read from one folder for the whole process (WatermarkLogos.Folder, which the app and the
// command line point at their data folder). Each test run gets one folder of its own (this file is shared by the
// Engines and App tests), set before any test starts and never changed: a test can't write into the real data folder,
// and tests running side by side never swap it under each other.

using System.Runtime.CompilerServices;
using Filee.Core.Presets;

namespace Filee.Engines.Tests;

internal static class TestLogoFolder
{
    [ModuleInitializer]
    internal static void Use()
    {
        var folder = Path.Combine(Path.GetTempPath(), "filee-tests-logos-" + Environment.ProcessId);
        Directory.CreateDirectory(folder);
        WatermarkLogos.Folder = folder;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(folder, true); } catch (IOException) { }
        };
    }
}
