// Curated image super-resolution models from upscayl/custom-models, pinned in upscale-models.json like the
// engines in engines.json. A model is downloaded when used, checked against its SHA-256 for both .param and .bin,
// and kept in engines/upscale-models/<model>/ by EngineInstaller. Custom models the user adds (#1869) are kept in
// engines/upscale-models/_custom/ with their scale and SHA-256 in models.json, and never reach the downloader.

using System.Security.Cryptography;
using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Upscale;

/// <summary>One curated image super-resolution model.</summary>
public sealed record UpscaleModel(
    string Id,
    string Name,
    int Scale,
    string License,
    string Author,
    string Description,
    long ParamSize,
    string ParamSha256,
    long BinSize,
    string BinSha256)
{
    public long TotalSize => ParamSize + BinSize;
    public string ParamFileName => $"{Id}.param";
    public string BinFileName => $"{Id}.bin";

    /// <summary>Added by the user from a .param/.bin pair (#1869), not downloaded.</summary>
    public bool IsCustom { get; init; }
}

public static class UpscaleModels
{
    public const string Default = "4x_NMKD-Superscale-SP_178000_G";

    private static readonly (IReadOnlyList<UpscaleModel> All, IReadOnlyDictionary<string, EngineComponent> Components) List = Load();

    /// <summary>Every curated model offered.</summary>
    public static IReadOnlyList<UpscaleModel> All => List.All;

    /// <summary>The downloads, for <see cref="EngineInstaller"/> (param and bin per model).</summary>
    internal static IReadOnlyDictionary<string, EngineComponent> Components => List.Components;

    /// <summary>Folder that receives one sub folder per model.</summary>
    public static string Root => Path.Combine(EngineEnvironment.DownloadRoot, "upscale-models");

    public static UpscaleModel? Find(string id) => All.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The folder containing both model files, or null while not installed.</summary>
    public static string? FolderOf(string id)
    {
        if (Find(id) is not { } model)
            return null;
        var folder = Path.Combine(Root, model.Id);
        if (!File.Exists(Path.Combine(folder, model.ParamFileName)) || !File.Exists(Path.Combine(folder, model.BinFileName)))
            return null;
        return new EngineInstaller(Http.Value, Root, Components).IsInstalled(PackageOf(model.Id)) ? folder : null;
    }

    public static bool IsInstalled(string id) =>
        Find(id) is not null ? FolderOf(id) is not null : FindCustom(id) is { } custom && CustomFilesExist(custom);

    /// <summary>
    /// False for a model a preset can't run with: a custom one that isn't added here or whose files are gone. Curated
    /// models download when used, and no model means the default.
    /// </summary>
    public static bool IsUsable(string? id) => string.IsNullOrWhiteSpace(id) || Find(id) is not null || IsInstalled(id);

    /// <summary>All models that have been downloaded and verified.</summary>
    public static IReadOnlyList<UpscaleModel> InstalledModels => All.Where(m => IsInstalled(m.Id)).ToList();

    /// <summary>Downloads model <paramref name="id"/> if not already installed; one download at a time.</summary>
    public static async Task<string> EnsureAsync(string id, IProgress<EngineInstallProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (Find(id) is not { } model)
            throw new ArgumentException($"Unknown upscale model '{id}'.", nameof(id));

        await OneAtATime.WaitAsync(cancellationToken);
        try
        {
            if (FolderOf(model.Id) is { } existing)
                return existing;

            var installer = new EngineInstaller(Http.Value, Root, Components);
            await installer.InstallAsync(PackageOf(model.Id), progress, cancellationToken);
            return FolderOf(model.Id) ?? throw new InvalidDataException($"The {model.Id} model files are missing after download.");
        }
        finally
        {
            OneAtATime.Release();
        }
    }

    /// <summary>Removes a downloaded model cleanly.</summary>
    public static void Uninstall(string id)
    {
        if (Find(id) is not { } model)
        {
            RemoveCustom(id);
            return;
        }
        new EngineInstaller(Http.Value, Root, Components).Uninstall(PackageOf(model.Id));
    }

    /// <summary>Folder of the custom models; a model id can't start with "_", so it never is a curated model's folder.</summary>
    public static string CustomRoot => Path.Combine(Root, "_custom");

    private static string CustomList => Path.Combine(CustomRoot, "models.json");

    private static readonly Lock CustomLock = new();

    /// <summary>
    /// The custom models added on this computer; none while the list can't be read (another program has it open). The
    /// donut asks for them when it opens, which must not fail for that.
    /// </summary>
    public static IReadOnlyList<UpscaleModel> Custom
    {
        get
        {
            lock (CustomLock)
            {
                try
                {
                    return ReadCustom();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return [];
                }
            }
        }
    }

    /// <summary>Curated models, then the custom ones: what the model pickers offer.</summary>
    public static IReadOnlyList<UpscaleModel> Choices => [.. All, .. Custom];

    public static UpscaleModel? FindCustom(string id) => Custom.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Adds the model in <paramref name="paramPath"/> and the .bin of the same name beside it, upscaling
    /// <paramref name="scale"/> times. The id is the file name, as <c>upscayl-bin -n</c> wants it. Adding an id again
    /// replaces it. Throws <see cref="ConversionRefusedException"/> with a message key for a name or file that can't be used.
    /// </summary>
    public static UpscaleModel AddCustom(string paramPath, int scale)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(scale, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(scale, 4);
        var id = Path.GetFileNameWithoutExtension(paramPath);
        // Same rule as a shared preset's model, so a preset naming it still passes the gallery check.
        if (!UpscaleOptions.IsModelId(id))
            throw new ConversionRefusedException("upscale.add_model_bad_name", id);
        if (Find(id) is not null)
            throw new ConversionRefusedException("upscale.add_model_taken", id);
        var binPath = Path.ChangeExtension(paramPath, ".bin");
        if (!File.Exists(paramPath) || !File.Exists(binPath))
            throw new ConversionRefusedException("upscale.add_model_no_bin", Path.GetFileName(binPath));

        lock (CustomLock)
        {
            Directory.CreateDirectory(CustomRoot);
            // First, so that nothing is copied when the list can't be read.
            var others = ReadCustom().Where(m => !string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)).ToList();
            var param = Path.Combine(CustomRoot, $"{id}.param");
            var bin = Path.Combine(CustomRoot, $"{id}.bin");
            CopyUnlessSame(paramPath, param);
            CopyUnlessSame(binPath, bin);
            var model = new UpscaleModel(id, id, scale, "", "", "", new FileInfo(param).Length, Sha256(param), new FileInfo(bin).Length, Sha256(bin))
            {
                IsCustom = true,
            };
            WriteCustom([.. others, model]);
            return model;
        }
    }

    /// <summary>
    /// The folder to run a custom model from, after checking its files still have the SHA-256 recorded when it was
    /// added: a changed file is refused, never run.
    /// </summary>
    public static string VerifyCustom(UpscaleModel model)
    {
        if (!CustomFilesExist(model))
            throw new ConversionRefusedException("error.upscale_model_missing", model.Id);
        if (!string.Equals(Sha256(Path.Combine(CustomRoot, model.ParamFileName)), model.ParamSha256, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Sha256(Path.Combine(CustomRoot, model.BinFileName)), model.BinSha256, StringComparison.OrdinalIgnoreCase))
            throw new ConversionRefusedException("error.upscale_model_changed", model.Id);
        return CustomRoot;
    }

    private static void RemoveCustom(string id)
    {
        lock (CustomLock)
        {
            var models = ReadCustom();
            if (models.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)) is not { } model)
                return;
            WriteCustom([.. models.Where(m => m != model)]);
            File.Delete(Path.Combine(CustomRoot, model.ParamFileName));
            File.Delete(Path.Combine(CustomRoot, model.BinFileName));
        }
    }

    private static bool CustomFilesExist(UpscaleModel model) =>
        File.Exists(Path.Combine(CustomRoot, model.ParamFileName)) && File.Exists(Path.Combine(CustomRoot, model.BinFileName));

    private static void CopyUnlessSame(string from, string to)
    {
        if (!string.Equals(Path.GetFullPath(from), Path.GetFullPath(to), StringComparison.OrdinalIgnoreCase))
            File.Copy(from, to, overwrite: true);
    }

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>
    /// The list as saved. An unreadable file throws: adding or removing a model writes the list again, and would
    /// otherwise write it without the models it couldn't read.
    /// </summary>
    private static List<UpscaleModel> ReadCustom()
    {
        if (!File.Exists(CustomList))
            return [];
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(CustomList));
            return [.. json.RootElement.EnumerateArray().Select(e => new UpscaleModel(
                e.GetProperty("id").GetString()!, e.GetProperty("id").GetString()!, e.GetProperty("scale").GetInt32(), "", "", "",
                e.GetProperty("paramSize").GetInt64(), e.GetProperty("paramSha256").GetString()!,
                e.GetProperty("binSize").GetInt64(), e.GetProperty("binSha256").GetString()!)
            {
                IsCustom = true,
            }).Where(m => UpscaleOptions.IsModelId(m.Id) && Find(m.Id) is null)];
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return [];
        }
    }

    private static void WriteCustom(IReadOnlyList<UpscaleModel> models)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartArray();
            foreach (var m in models)
            {
                writer.WriteStartObject();
                writer.WriteString("id", m.Id);
                writer.WriteNumber("scale", m.Scale);
                writer.WriteNumber("paramSize", m.ParamSize);
                writer.WriteString("paramSha256", m.ParamSha256);
                writer.WriteNumber("binSize", m.BinSize);
                writer.WriteString("binSha256", m.BinSha256);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        File.WriteAllBytes(CustomList, buffer.ToArray());
    }

    private static readonly SemaphoreSlim OneAtATime = new(1, 1);

    private static readonly Lazy<HttpClient> Http = new(() => EngineInstaller.CreateHttpClient(TimeSpan.FromMinutes(10)));

    private static EnginePackage PackageOf(string id) =>
        new("upscale-model-" + id, [$"{id}-param", $"{id}-bin"], Components[$"{id}-param"].Size + Components[$"{id}-bin"].Size, ["upscaler"]);

    private static (IReadOnlyList<UpscaleModel>, IReadOnlyDictionary<string, EngineComponent>) Load()
    {
        using var stream = typeof(UpscaleModels).Assembly.GetManifestResourceStream("Filee.Engines.upscale-models.json")
                           ?? throw new InvalidOperationException("Embedded upscale-models.json is missing.");
        using var json = JsonDocument.Parse(stream);
        var urlTemplate = json.RootElement.GetProperty("url").GetString()!;
        var commit = json.RootElement.GetProperty("commit").GetString()!;

        var models = new List<UpscaleModel>();
        var components = new Dictionary<string, EngineComponent>();

        foreach (var entry in json.RootElement.GetProperty("models").EnumerateObject())
        {
            var id = entry.Name;
            var name = entry.Value.GetProperty("name").GetString()!;
            var scale = entry.Value.GetProperty("scale").GetInt32();
            var license = entry.Value.GetProperty("license").GetString()!;
            var author = entry.Value.GetProperty("author").GetString()!;
            var description = entry.Value.GetProperty("description").GetString()!;

            var paramEl = entry.Value.GetProperty("param");
            var paramSha256 = paramEl.GetProperty("sha256").GetString()!;
            var paramSize = paramEl.GetProperty("size").GetInt64();

            var binEl = entry.Value.GetProperty("bin");
            var binSha256 = binEl.GetProperty("sha256").GetString()!;
            var binSize = binEl.GetProperty("size").GetInt64();

            models.Add(new UpscaleModel(id, name, scale, license, author, description, paramSize, paramSha256, binSize, binSha256));

            components[$"{id}-param"] = new EngineComponent(
                $"{id}-param",
                commit,
                string.Format(System.Globalization.CultureInfo.InvariantCulture, urlTemplate, $"{id}.param"),
                paramSha256,
                paramSize,
                "ncnn-param");

            components[$"{id}-bin"] = new EngineComponent(
                $"{id}-bin",
                commit,
                string.Format(System.Globalization.CultureInfo.InvariantCulture, urlTemplate, $"{id}.bin"),
                binSha256,
                binSize,
                "ncnn-bin");
        }

        return (models, components);
    }
}
