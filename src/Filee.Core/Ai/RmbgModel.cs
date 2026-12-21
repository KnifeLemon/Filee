// Fase 3 (Juanvert): the optional BRIA RMBG-1.4 model behind "Hapus Background AI".
//
// The weights are NOT bundled with Juanvert and are never downloaded silently: the UI asks first, naming the
// size and the licence, and only then calls DownloadAsync. That one download is the only network access this
// feature ever makes; afterwards the converter runs fully offline. The file is pinned by size and SHA-256 and
// is moved into place only after both match, so a truncated or substituted download can never be loaded.
//
// Licence: bria-rmbg-1.4, a Creative Commons licence for non-commercial use; commercial use needs a commercial
// agreement with BRIA (see THIRD-PARTY-NOTICES.md). Juanvert does not redistribute the weights: each user
// fetches them from BRIA's own Hugging Face repository, for their own non-commercial use.

using System.Net.Http.Headers;
using System.Security.Cryptography;
using Filee.Core.Settings;

namespace Filee.Core.Ai;

/// <summary>
/// The pinned RMBG-1.4 ONNX model: where it lives in Juanvert's data folder, whether it is there, and the one
/// consented download that puts it there.
/// </summary>
public static class RmbgModel
{
    /// <summary>Converter id of the engine that runs this model (Filee.Engines/Ai/RmbgConverter.cs).</summary>
    public const string ConverterId = "rmbg-ai";

    /// <summary>Preset id of "Hapus Background AI".</summary>
    public const string PresetId = "remove-background-ai";

    /// <summary>The only URL this feature ever fetches: BRIA's own ONNX export on Hugging Face.</summary>
    public const string DownloadUrl =
        "https://huggingface.co/briaai/RMBG-1.4/resolve/main/onnx/model.onnx";

    /// <summary>Exact size of the pinned file, in bytes (about 168 MiB).</summary>
    public const long ExpectedSizeBytes = 176_153_355;

    /// <summary>SHA-256 of the pinned file, lower-case hex. A download that hashes differently is discarded.</summary>
    public const string ExpectedSha256 =
        "8cafcf770b06757c4eaced21b1a88e57fd2b66de01b8045f35f01535ba742e0f";

    /// <summary>Licence name as the model card declares it; non-commercial use only (see the file header).</summary>
    public const string LicenseName = "bria-rmbg-1.4";

    /// <summary>Model card the consent dialog links to, so the licence can be read before downloading.</summary>
    public const string ModelCardUrl = "https://huggingface.co/briaai/RMBG-1.4";

    private const string ModelFileName = "model.onnx";

    /// <summary>
    /// Folder holding the model: <c>models\rmbg-1.4</c> under Juanvert's local data folder
    /// (%LOCALAPPDATA%\Juanvert on Windows), or under the portable / JUANVERT_DATA_DIR data folder when one is
    /// selected, so a portable copy carries its model with it and never touches the installed copy's.
    /// </summary>
    public static string ModelDirectory => Path.Combine(
        UserDataStore.OverrideDirectory ?? AppIdentity.LocalDataDirectory, "models", "rmbg-1.4");

    /// <summary>Full path of the model file the converter loads.</summary>
    public static string ModelPath => Path.Combine(ModelDirectory, ModelFileName);

    /// <summary>
    /// True when a file of exactly the pinned size sits at <see cref="ModelPath"/>. Cheap enough for
    /// <c>IConverter.GetStatus()</c>; the hash is verified at download time and again by
    /// <see cref="VerifyAsync"/> before first use in a session is the converter's choice.
    /// </summary>
    public static bool IsDownloaded =>
        File.Exists(ModelPath) && new FileInfo(ModelPath).Length == ExpectedSizeBytes;

    // One download at a time: a second caller waits, then finds the model already there and returns.
    private static readonly SemaphoreSlim DownloadGate = new(1, 1);

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        // No overall timeout: 176 MB on a slow link legitimately takes a while. The caller's cancellation
        // token is the way out, and the UI shows progress with a cancel button.
        var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(AppIdentity.Name, "1.0"));
        return http;
    }

    /// <summary>
    /// Downloads the model after the user agreed to it, reporting progress as 0..1. Streams to
    /// <c>model.onnx.part</c> beside the target, verifies size and SHA-256, and only then renames it into
    /// place (replacing a corrupt earlier file). On cancellation or any failure the <c>.part</c> file is
    /// removed and the exception propagates; nothing half-downloaded is ever left loadable. Does nothing
    /// (beyond reporting 1) when the pinned model is already present and verifies.
    /// </summary>
    /// <param name="progress">Receives the fraction downloaded, 0..1; null when nobody listens.</param>
    /// <param name="cancellationToken">Cancels the download; the partial file is deleted.</param>
    public static Task DownloadAsync(IProgress<double>? progress = null,
        CancellationToken cancellationToken = default) =>
        DownloadAsync(Http, ModelPath, progress, cancellationToken);

    /// <summary>The download itself, with the client and destination injectable for tests.</summary>
    internal static async Task DownloadAsync(HttpClient http, string destinationPath,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        await DownloadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(destinationPath)
                && new FileInfo(destinationPath).Length == ExpectedSizeBytes
                && await HashMatchesAsync(destinationPath, cancellationToken).ConfigureAwait(false))
            {
                progress?.Report(1);
                return;
            }

            var directory = Path.GetDirectoryName(destinationPath)
                ?? throw new ArgumentException("The model path has no folder.", nameof(destinationPath));
            Directory.CreateDirectory(directory);
            var partPath = destinationPath + ".part";
            try
            {
                await FetchToPartAsync(http, partPath, progress, cancellationToken).ConfigureAwait(false);
                await VerifyPartAsync(partPath, cancellationToken).ConfigureAwait(false);
                // Same folder, so the rename is atomic: the converter sees the old file or the verified
                // new one, never a half-written model.
                File.Move(partPath, destinationPath, overwrite: true);
                progress?.Report(1);
            }
            catch (Exception downloadFailure)
            {
                DeletePart(partPath, downloadFailure);
                throw;
            }
        }
        finally
        {
            DownloadGate.Release();
        }
    }

    private static async Task FetchToPartAsync(HttpClient http, string partPath,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        using var response = await http
            .GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var part = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 81920, useAsync: true);
        var buffer = new byte[81920];
        long downloaded = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            downloaded += read;
            if (downloaded > ExpectedSizeBytes)
                throw new InvalidDataException(
                    $"The RMBG-1.4 download is larger than the pinned {ExpectedSizeBytes} bytes; discarding it.");
            await part.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            progress?.Report((double)downloaded / ExpectedSizeBytes);
        }
        await part.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task VerifyPartAsync(string partPath, CancellationToken cancellationToken)
    {
        var size = new FileInfo(partPath).Length;
        if (size != ExpectedSizeBytes)
            throw new InvalidDataException(
                $"The RMBG-1.4 download is {size} bytes, not the pinned {ExpectedSizeBytes}; discarding it.");
        if (!await HashMatchesAsync(partPath, cancellationToken).ConfigureAwait(false))
            throw new InvalidDataException(
                "The RMBG-1.4 download does not match its pinned SHA-256; discarding it.");
    }

    /// <summary>
    /// True when the file at <paramref name="path"/> hashes to the pinned SHA-256. False, not an
    /// exception, when the file is not there: a missing model is an ordinary state, not a failure.
    /// </summary>
    internal static async Task<bool> HashMatchesAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
            return false;
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 81920, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return string.Equals(Convert.ToHexStringLower(hash), ExpectedSha256, StringComparison.Ordinal);
    }

    /// <summary>
    /// Re-checks the installed model against the pinned size and SHA-256. False when it is absent, the wrong
    /// size, or corrupted (the UI then offers the download again; <see cref="DownloadAsync(IProgress{double}, CancellationToken)"/>
    /// replaces the bad file only after the new one verifies).
    /// </summary>
    public static async Task<bool> VerifyAsync(CancellationToken cancellationToken = default) =>
        IsDownloaded && await HashMatchesAsync(ModelPath, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Deletes the downloaded model (Settings offers this to reclaim the 176 MB). True when a file was
    /// removed; the preset then behaves as before the download and offers it again.
    /// </summary>
    public static bool Delete()
    {
        if (!File.Exists(ModelPath))
            return false;
        File.Delete(ModelPath);
        return true;
    }

    private static void DeletePart(string partPath, Exception downloadFailure)
    {
        try
        {
            if (File.Exists(partPath))
                File.Delete(partPath);
        }
        catch (Exception deleteFailure) when (deleteFailure is IOException or UnauthorizedAccessException)
        {
            // The partial file could not be removed (locked, read-only folder). Say so, naming the file,
            // instead of silently leaving 176 MB of debris; the original failure stays the inner exception.
            throw new IOException(
                $"The RMBG-1.4 download failed and its partial file could not be deleted: {partPath}",
                downloadFailure);
        }
    }
}
