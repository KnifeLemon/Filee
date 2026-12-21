// Verto: packs VertoExplorerMenu.msix, the UNSIGNED sparse package behind the
// Windows 11 top-level "Konversi dengan Verto" Explorer menu entry.
// Identity is separate from Filee and from the former Juanvert identity:
// package Verto.ExplorerMenu, CLSID 14F8E9BC-682E-4487-8398-258DA3B7BFAF
// (Juanvert used Juanvert.ExplorerMenu / 32E9C8F6-8FD7-4BFB-A06B-3D0F7E9293B5;
// the Verto CLSID is deliberately new so old and new packages never fight
// over one CLSID during migration). See
// build/verto-explorer-menu-AppxManifest.xml.
//
// Run by build/verto-build-explorer-menu.ps1 (which copies this file to a
// .cs name in build/.cache first, because `dotnet run` needs a .cs extension):
//   dotnet run make-verto-explorer-package.cs -- <output folder> <manifest path> <logo png path>
//
// Uses the Windows packaging API (AppxPackaging.dll, part of Windows 10/11): it
// validates the manifest and writes the block map and content types exactly like
// MakeAppx, so no Windows SDK is needed. Adapted from
// build/tools/make-explorer-package.cs (Filee, MIT License, see LICENSE).
// The package is intentionally left unsigned: Windows 11 registers it with
// Add-AppxPackage -AllowUnsigned from an elevated PowerShell (see
// docs/VERTO-INSTALLER.md). No code-signing certificate is involved.
#:property AllowUnsafeBlocks=true
#:property PublishAot=false

using System.Runtime.InteropServices;
using System.Text;

if (args.Length != 3)
{
    Console.Error.WriteLine("usage: dotnet run make-verto-explorer-package.cs -- <output folder> <manifest path> <logo png path>");
    return 2;
}
var output = Path.GetFullPath(args[0]);
var manifestPath = Path.GetFullPath(args[1]);
var logoPath = Path.GetFullPath(args[2]);
if (!File.Exists(manifestPath)) { Console.Error.WriteLine($"Manifest tidak ada: {manifestPath}"); return 2; }
if (!File.Exists(logoPath)) { Console.Error.WriteLine($"Logo tidak ada: {logoPath}"); return 2; }

// Guard rail: refuse to pack a manifest that still carries the Filee or the
// former Juanvert identity, so this tool can never silently produce a package
// that collides with either of them.
var manifest = File.ReadAllText(manifestPath);
foreach (var forbidden in new[] { "Filee.ExplorerMenu", "6DB0E670-807F-4D22-BE3F-20492D0F4AB1", "Filee.exe", "FileeExplorerMenu.dll", "Juanvert.ExplorerMenu", "32E9C8F6-8FD7-4BFB-A06B-3D0F7E9293B5", "Juanvert.exe", "JuanvertExplorerMenu.dll", "CN=Juanvert" })
{
    if (manifest.Contains(forbidden, StringComparison.OrdinalIgnoreCase))
    {
        Console.Error.WriteLine($"Manifest masih mengandung identitas lama (Filee/Juanvert): {forbidden}. Berhenti.");
        return 2;
    }
}
foreach (var required in new[] { "Verto.ExplorerMenu", "14F8E9BC-682E-4487-8398-258DA3B7BFAF", "Verto.exe", "VertoExplorerMenu.dll", "OID.2.25.311729368913984317654407730594956997722=1" })
{
    if (!manifest.Contains(required, StringComparison.Ordinal))
    {
        Console.Error.WriteLine($"Manifest kehilangan identitas Verto: {required}. Berhenti.");
        return 2;
    }
}

Directory.CreateDirectory(output);
var packagePath = Path.Combine(output, "VertoExplorerMenu.msix");
Appx.Pack(packagePath, manifestPath, [(@"Assets\Logo.png", logoPath, "image/png")]);
Console.WriteLine($"Wrote {packagePath} ({new FileInfo(packagePath).Length:N0} bytes, unsigned sparse package)");
return 0;

/// <summary>Minimal raw-vtable client of IAppxFactory / IAppxPackageWriter (no COM interop marshalling needed).</summary>
internal static unsafe class Appx
{
    private static readonly Guid ClsidAppxFactory = new("5842a140-ff9f-4166-8f5c-62f5b7b0c781");
    private static readonly Guid IidAppxFactory = new("beb94909-e451-438b-b5a7-d79e767b75d8");
    private const uint ClsctxInprocServer = 1;
    private const uint CoinitMultithreaded = 0;
    private const int RpcEChangedMode = unchecked((int)0x80010106);
    private const uint StgmRead = 0, StgmWrite = 1, StgmShareDenyWrite = 0x20, StgmShareExclusive = 0x10, StgmCreate = 0x1000;
    private const int AppxCompressionNormal = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct PackageSettings
    {
        public int ForceZip32;
        public nint HashMethod; // IUri*
    }

    public static void Pack(string packagePath, string manifestPath, IEnumerable<(string Name, string Path, string Type)> payload)
    {
        var init = CoInitializeEx(0, CoinitMultithreaded);
        if (init != RpcEChangedMode) // the console main thread may already be an MTA/STA; either works
            Check(init, "CoInitializeEx");
        nint factory = 0, output = 0, hash = 0, writer = 0;
        try
        {
            var clsid = ClsidAppxFactory;
            var iid = IidAppxFactory;
            Check(CoCreateInstance(&clsid, 0, ClsctxInprocServer, &iid, out factory), "CoCreateInstance(AppxFactory)");
            Check(SHCreateStreamOnFileEx(packagePath, StgmCreate | StgmWrite | StgmShareExclusive, 0x80, 1, 0, out output), "create " + packagePath);
            Check(CreateUri("http://www.w3.org/2001/04/xmlenc#sha256", 0, 0, out hash), "CreateUri");
            var settings = new PackageSettings { ForceZip32 = 1, HashMethod = hash };
            // IAppxFactory::CreatePackageWriter(IStream*, APPX_PACKAGE_SETTINGS*, IAppxPackageWriter**) is slot 3.
            var create = (delegate* unmanaged[Stdcall]<nint, nint, PackageSettings*, nint*, int>)Slot(factory, 3);
            nint created;
            Check(create(factory, output, &settings, &created), "CreatePackageWriter");
            writer = created;

            foreach (var (name, path, type) in payload)
            {
                Check(SHCreateStreamOnFileEx(path, StgmRead | StgmShareDenyWrite, 0, 0, 0, out var input), "open " + path);
                try
                {
                    // IAppxPackageWriter::AddPayloadFile(LPCWSTR, LPCWSTR, APPX_COMPRESSION_OPTION, IStream*) is slot 3.
                    var add = (delegate* unmanaged[Stdcall]<nint, char*, char*, int, nint, int>)Slot(writer, 3);
                    fixed (char* n = name)
                    fixed (char* t = type)
                        Check(add(writer, n, t, AppxCompressionNormal, input), "AddPayloadFile " + name);
                }
                finally
                {
                    Release(input);
                }
            }

            Check(SHCreateStreamOnFileEx(manifestPath, StgmRead | StgmShareDenyWrite, 0, 0, 0, out var manifest), "open manifest");
            try
            {
                // IAppxPackageWriter::Close(IStream* manifest) is slot 4; it validates the manifest against the schema.
                var close = (delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(writer, 4);
                Check(close(writer, manifest), "Close (manifest validation)");
            }
            finally
            {
                Release(manifest);
            }
        }
        finally
        {
            Release(writer);
            Release(hash);
            Release(output);
            Release(factory);
        }
    }

    private static nint Slot(nint instance, int index) => (*(nint**)instance)[index];

    private static void Release(nint instance)
    {
        if (instance != 0)
            ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(instance, 2))(instance);
    }

    private static void Check(int hr, string what)
    {
        if (hr < 0)
            throw new InvalidOperationException($"{what} failed: 0x{hr:X8} {Marshal.GetExceptionForHR(hr)?.Message}");
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(nint reserved, uint coinit);

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, out nint instance);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateStreamOnFileEx(string file, uint mode, uint attributes, int create, nint template, out nint stream);

    [DllImport("urlmon.dll", CharSet = CharSet.Unicode)]
    private static extern int CreateUri(string uri, uint flags, nuint reserved, out nint result);
}
