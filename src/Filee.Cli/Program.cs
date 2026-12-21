// Entry point of verto-cli.exe (run as "verto" through cli\verto.cmd). Ctrl+C cancels the running conversion or
// stops watching; a second Ctrl+C ends the process at once.

using System.Text;
using Filee.Cli;
using Filee.Core.Settings;

Console.OutputEncoding = Encoding.UTF8;
Environment.SetEnvironmentVariable("FILEE_AI_API_KEY", null); // dropped, not kept: no translator (Fase 1)
IDisposable? portable;
try { portable = PortableMode.Initialize(); }
catch (PortableStorageException ex)
{
    Console.Error.WriteLine(new EnglishTexts().Format("startup.portable_unwritable", ex.DataDirectory));
    return 1;
}
using var portableScope = portable;
if (portable is null && UserDataStore.OverrideDirectory is null)
{
    // Same one-time copy as the app: settings, presets and the RMBG model come over from the Juanvert
    // folders, so the command line never starts from empty settings or re-downloads the model.
    try { AppIdentity.MigrateLegacyData(); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine("Verto could not copy its data from the Juanvert folders (" + ex.Message +
                                "). Nothing was changed; free some disk space or fix the folder permissions, then try again.");
        return 1;
    }
}
using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    if (cancel.IsCancellationRequested)
        return;
    e.Cancel = true;
    cancel.Cancel();
};
return await Cli.RunAsync(args, Console.Out, Console.Error, cancel.Token);
