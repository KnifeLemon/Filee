// "Shrink": the size a picture has to fit, as people type it ("200 KB", "1.5 MB", "2mb", "500k", "1,000 KB") and as the
// presets name it (Discord, Gmail, WhatsApp, and the user's own). Kilo- and megabytes are 1,000 and 1,000,000 bytes, as
// Filee shows sizes elsewhere (SizeLimit): a file under 100,000 bytes is also under a site that counts 102,400.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Filee.Core.Shrink;

public static partial class SizeTarget
{
    /// <summary>The smallest target taken: below it no picture or PDF is worth having.</summary>
    public const long MinBytes = 1_000;

    [GeneratedRegex(@"^\s*(?<n>\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:[.,]\d+)?)\s*(?<u>b|bytes?|k|kb|kib|m|mb|mib|g|gb|gib)?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Pattern();

    /// <summary>
    /// The bytes <paramref name="text"/> stands for, or null when it isn't a size (or is under <see cref="MinBytes"/>).
    /// A bare number is kilobytes, as upload forms ask for them. KiB and MiB count 1,024s. A comma before exactly three
    /// digits separates thousands ("1,000 KB" is a megabyte); before other digits it is a decimal comma ("1,5 MB").
    /// </summary>
    public static long? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || Pattern().Match(text) is not { Success: true } m)
            return null;
        var number = m.Groups["n"].Value;
        number = ThousandsComma().IsMatch(number) ? number.Replace(",", "") : number.Replace(',', '.');
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
            return null;
        var factor = m.Groups["u"].Value.ToLowerInvariant() switch
        {
            "b" or "byte" or "bytes" => 1d,
            "" or "k" or "kb" => 1e3,
            "kib" => 1024d,
            "m" or "mb" => 1e6,
            "mib" => 1024d * 1024,
            "g" or "gb" => 1e9,
            "gib" => 1024d * 1024 * 1024,
            _ => 0,
        };
        var bytes = n * factor;
        return bytes is >= MinBytes and <= 1e12 ? (long)Math.Floor(bytes) : null;
    }

    [GeneratedRegex(@"^\d{1,3}(?:,\d{3})+(?:\.\d+)?$")]
    private static partial Regex ThousandsComma();

    /// <summary>"200 KB", "1.5 MB": <paramref name="bytes"/> as Filee writes sizes.</summary>
    public static string Format(long bytes) => bytes >= 1_000_000
        ? string.Create(CultureInfo.InvariantCulture, $"{bytes / 1e6:0.##} MB")
        : string.Create(CultureInfo.InvariantCulture, $"{bytes / 1e3:0.##} KB");
}

/// <summary>A size to shrink to, with a name (Discord, Gmail …).</summary>
public sealed class SizePreset
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>The size as typed ("10 MB"); see <see cref="SizeTarget.Parse"/>.</summary>
    public string Size { get; set; } = "";

    /// <summary>The localization key of a built-in preset's name (<c>clean.size.discord</c>); null for the user's own.</summary>
    [JsonIgnore]
    public string? NameKey { get; init; }

    [JsonIgnore]
    public long? Bytes => SizeTarget.Parse(Size);
}

/// <summary>
/// The size presets: the built-in ones, then the user's own from <c>size-presets.json</c> in Filee's data folder (a JSON
/// array of <see cref="SizePreset"/>; one with a built-in's id replaces it).
/// </summary>
public static class SizePresets
{
    public const string FileName = "size-presets.json";

    public static IReadOnlyList<SizePreset> BuiltIn { get; } =
    [
        // Sites' own limits for a file: Discord's upload without Nitro, Gmail's attachments, WhatsApp's photos and videos.
        // Upload forms with their own limits (a government portal's 100 KB photo) go in the user's own list.
        new() { Id = "discord", Name = "Discord (10 MB)", Size = "10 MB", NameKey = "clean.size.discord" },
        new() { Id = "gmail", Name = "Gmail attachment (25 MB)", Size = "25 MB", NameKey = "clean.size.gmail" },
        new() { Id = "whatsapp", Name = "WhatsApp (16 MB)", Size = "16 MB", NameKey = "clean.size.whatsapp" },
    ];

    /// <summary>The built-in presets with the user's from <paramref name="dataFolder"/> merged in; a broken file is ignored.</summary>
    public static IReadOnlyList<SizePreset> Load(string? dataFolder)
    {
        var list = BuiltIn.Select(p => new SizePreset { Id = p.Id, Name = p.Name, Size = p.Size, NameKey = p.NameKey }).ToList();
        if (string.IsNullOrEmpty(dataFolder))
            return list;
        var path = Path.Combine(dataFolder, FileName);
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 1_000_000)
                return list;
            var own = JsonSerializer.Deserialize(File.ReadAllText(path), SizePresetJsonContext.Default.ListSizePreset) ?? [];
            foreach (var preset in own.Where(p => p.Bytes is not null && !string.IsNullOrWhiteSpace(p.Name)))
            {
                if (string.IsNullOrWhiteSpace(preset.Id))
                    preset.Id = "own-" + preset.Name.Trim().ToLowerInvariant();
                var at = list.FindIndex(p => p.Id == preset.Id);
                if (at >= 0)
                    list[at] = preset;
                else
                    list.Add(preset);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        return list;
    }

    /// <summary>Writes the user's own presets (those that aren't built in, or that change one).</summary>
    public static void SaveOwn(string dataFolder, IEnumerable<SizePreset> presets)
    {
        var own = presets.Where(p => BuiltIn.FirstOrDefault(b => b.Id == p.Id) is not { } b
            || b.Name != p.Name || b.Size != p.Size).ToList();
        Directory.CreateDirectory(dataFolder);
        File.WriteAllText(Path.Combine(dataFolder, FileName), JsonSerializer.Serialize(own, SizePresetJsonContext.Default.ListSizePreset));
    }

    /// <summary>
    /// The bytes <paramref name="text"/> stands for: a preset's id or name, else a size as typed; null for neither.
    /// </summary>
    public static long? Resolve(string? text, IReadOnlyList<SizePreset> presets)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var preset = presets.FirstOrDefault(p => string.Equals(p.Id, text.Trim(), StringComparison.OrdinalIgnoreCase)
            || string.Equals(p.Name, text.Trim(), StringComparison.OrdinalIgnoreCase));
        return preset?.Bytes ?? SizeTarget.Parse(text);
    }
}

[JsonSerializable(typeof(List<SizePreset>))]
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true, WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class SizePresetJsonContext : JsonSerializerContext;
