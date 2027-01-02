// Kiwix ZIM archives (.zim, #1902): synthetic OpenZIM fixtures cover header, MIME list, dirents, redirects, metadata,
// stored / Zstd / extended clusters, HTML rendering, downstream routes, budgets and damaged archives.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Ebooks.Zim;
using Filee.Engines.Infrastructure;
using PdfSharp.Pdf.IO;
using SharpCompress.Compressors.ZStandard;

#pragma warning disable CA1416 // PDFium ships for every desktop platform Filee targets.

namespace Filee.Engines.Tests;

public class ZimTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Open_reads_header_mimes_metadata_articles_redirects_and_blobs()
    {
        var path = ZimFixture.Write(fx.NewFolder(), extended: false, zstd: false);
        using var zim = ZimArchive.Open(path, Ct);
        Assert.Equal((5, 0, 9u, 2u), (zim.Header.MajorVersion, zim.Header.MinorVersion, zim.Header.ArticleCount, zim.Header.ClusterCount));
        Assert.Contains("text/html", zim.MimeTypes);
        Assert.Equal("Kiwix test book", zim.MetadataText("Title"));
        Assert.Equal("en", zim.MetadataText("Language"));
        Assert.Equal(2, zim.Articles.Count);
        Assert.Equal("A/Main_Page.html", zim.Articles[0].Key);
        Assert.Equal("A/Second.html", zim.Articles[1].Key);
        Assert.True(zim.TryResolveKey("A/Old.html", out var target));
        Assert.Equal("A/Main_Page.html", target.Key);
        Assert.Contains("<h1>Main</h1>", Encoding.UTF8.GetString(zim.GetBlob(target, Ct)!));
        Assert.True(zim.TryResolveKey("I/logo.png", out var logo));
        Assert.Equal("PNG", Encoding.UTF8.GetString(zim.GetBlob(logo, Ct)!));
        Assert.Equal("body{color:red}", Encoding.UTF8.GetString(zim.GetBlob(zim.ByKey["-/s/style.css"], Ct)!));
    }

    [Fact]
    public void Zstd_and_extended_cluster_offsets_are_read()
    {
        var path = ZimFixture.Write(fx.NewFolder(), extended: true, zstd: true);
        using var zim = ZimArchive.Open(path, Ct);
        Assert.Equal("Kiwix test book", zim.MetadataText("Title"));
        Assert.Contains("<h1>Main</h1>", Encoding.UTF8.GetString(zim.GetBlob(zim.Articles[0], Ct)!));
        Assert.Contains("<h1>Second</h1>", Encoding.UTF8.GetString(zim.GetBlob(zim.Articles[1], Ct)!));
        Assert.Equal("PNG", Encoding.UTF8.GetString(zim.GetBlob(zim.ByKey["I/logo.png"], Ct)!));
    }

    [Fact]
    public async Task Zim_to_html_embeds_assets_rewrites_links_and_drops_unsafe_markup()
    {
        var path = ZimFixture.Write(fx.NewFolder(), extended: false, zstd: false);
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "html" });
        Assert.Equal(JobState.Completed, job.State);
        var html = await File.ReadAllTextAsync(job.Outputs.Single(), Ct);
        Assert.Contains("<title>Kiwix test book</title>", html);
        Assert.Contains("href=\"#zim-a0\"", html); // table of contents and the redirect link
        Assert.Contains("href=\"#zim-a1\"", html); // link to the second article
        Assert.Contains("data:image/png;base64,", html); // embedded image
        Assert.Contains("body{color:red}", html); // embedded style sheet
        Assert.Contains("https://example.org/external", html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("onclick", html);
        Assert.DoesNotContain("javascript:", html);
    }

    [Theory]
    [InlineData("pdf")]
    [InlineData("txt")]
    [InlineData("md")]
    public async Task Zim_converts_to_pdf_and_text_formats(string target)
    {
        var path = ZimFixture.Write(fx.NewFolder(), extended: false, zstd: false);
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = target });
        Assert.Equal(JobState.Completed, job.State);
        var output = job.Outputs.Single();
        if (target == "pdf")
        {
            using var pdf = PdfReader.Open(output, PdfDocumentOpenMode.Import);
            Assert.True(pdf.PageCount >= 1);
        }
        else
        {
            var text = await File.ReadAllTextAsync(output, Ct);
            Assert.Contains("Main", text);
            Assert.Contains("Second", text);
        }
    }

    [Fact]
    public void Too_many_articles_are_limited_with_a_notice()
    {
        var path = ZimFixture.WriteManyArticles(fx.NewFolder(), ZimHtmlBuilder.MaxArticles + 5);
        string? notice = null;
        var result = ZimFixture.BuildHtml(path, value => notice = value, Ct);
        Assert.Equal(ZimHtmlBuilder.MaxArticles, result.IncludedArticles);
        Assert.True(result.ArticlesLeftOut);
        Assert.Equal("notice.zim_articles_left_out", notice);
        Assert.Equal(ZimHtmlBuilder.MaxArticles + 5, result.TotalArticles);
        Assert.Equal(ZimHtmlBuilder.MaxArticles, result.Html.Split("<section id=\"zim-a", StringSplitOptions.None).Length - 1);
    }

    [Theory]
    [InlineData("bad-magic", "error.zim_not_zim")]
    [InlineData("truncated-header", "error.zim_not_zim")]
    [InlineData("bad-version", "error.zim_unsupported_version")]
    [InlineData("bad-mime-pos", null)]
    [InlineData("bad-cluster-offset", null)]
    [InlineData("bad-compression", "error.zim_unsupported_compression")]
    [InlineData("truncated-body", null)]
    public void Damaged_archives_are_refused(string damage, string? errorKey)
    {
        var clean = ZimFixture.Write(fx.NewFolder(), extended: false, zstd: false);
        var bytes = File.ReadAllBytes(clean);
        var broken = Path.Combine(Path.GetDirectoryName(clean)!, damage + ".zim");
        switch (damage)
        {
            case "bad-magic":
                bytes[0] = 0;
                break;
            case "truncated-header":
                bytes = bytes[..40];
                break;
            case "bad-version":
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), 99);
                break;
            case "bad-mime-pos":
                BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(56), 64);
                break;
            case "bad-cluster-offset":
                BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan((int)BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(48))), ulong.MaxValue);
                break;
            case "bad-compression":
                var firstCluster = (int)BinaryPrimitives.ReadUInt64LittleEndian(
                    bytes.AsSpan((int)BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(48))));
                bytes[firstCluster] = 3; // bzip2
                break;
            case "truncated-body":
                bytes = bytes[..(bytes.Length / 2)];
                break;
        }
        File.WriteAllBytes(broken, bytes);
        if (errorKey is not null)
        {
            var ex = Assert.Throws<ConversionRefusedException>(() => ZimArchive.Open(broken, Ct));
            Assert.Equal(errorKey, ex.ErrorKey);
        }
        else
        {
            Assert.ThrowsAny<Exception>(() => ZimArchive.Open(broken, Ct));
        }
    }

    [Fact]
    public void Cancellation_stops_reading()
    {
        var path = ZimFixture.Write(fx.NewFolder(), extended: false, zstd: false);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => ZimArchive.Open(path, cts.Token));
    }
}

/// <summary>Writes valid synthetic OpenZIM 5 files for deterministic unit mechanics.</summary>
internal static class ZimFixture
{
    private sealed record Entry(char Ns, string Path, string Title, string Mime, byte[] Blob, int Cluster = 0, int Redirect = -1);

    public static string Write(string folder, bool extended, bool zstd) =>
        WriteEntries(folder,
        [
            new('-', "s/style.css", "", "text/css", Encoding.UTF8.GetBytes("body{color:red}"), 0),
            new('I', "logo.png", "", "image/png", Encoding.UTF8.GetBytes("PNG"), 1),
            new('A', "Main_Page.html", "Main", "text/html",
                Encoding.UTF8.GetBytes("<html><head><title>Main</title><link rel=\"stylesheet\" href=\"../-/s/style.css\"></head><body>"
                    + "<h1>Main</h1><img src=\"../I/logo.png\" onclick=\"evil()\"><script>evil()</script>"
                    + "<a href=\"Old.html\">old</a><a href=\"Second.html\">second</a>"
                    + "<a href=\"javascript:evil()\">bad</a><a href=\"https://example.org/external\">ext</a></body></html>"), 0),
            new('A', "Second.html", "Second", "text/html", Encoding.UTF8.GetBytes("<html><body><h1>Second</h1></body></html>"), 0),
            new('A', "Old.html", "Old", "", [], 0, Redirect: 2),
            new('M', "Title", "", "text/plain", Encoding.UTF8.GetBytes("Title=Kiwix test book"), 1),
            new('M', "Language", "", "text/plain", Encoding.UTF8.GetBytes("Language=en"), 1),
            new('M', "Description", "", "text/plain", Encoding.UTF8.GetBytes("Description=Kiwix fixture"), 1),
            new('M', "Counter", "", "text/plain", Encoding.UTF8.GetBytes("Counter=text/html=2;"), 1),
        ], extended, zstd, mainPage: 2);

    public static string WriteManyArticles(string folder, int count)
    {
        var entries = new List<Entry>
        {
            new('M', "Title", "", "text/plain", Encoding.UTF8.GetBytes("Title=Many"), 0),
        };
        for (var i = 0; i < count; i++)
            entries.Add(new('A', $"Article_{i:D4}.html", $"Article {i:D4}", "text/html",
                Encoding.UTF8.GetBytes($"<html><body><p>Text {i}</p></body></html>"), 0));
        return WriteEntries(folder, entries, extended: false, zstd: false, mainPage: 1);
    }

    public static ZimRenderResult BuildHtml(string path, Action<string> notice, CancellationToken ct)
    {
        using var archive = ZimArchive.Open(path, ct);
        return new ZimHtmlBuilder(archive).Render(path, null, ct, notice);
    }

    private static string WriteEntries(string folder, IReadOnlyList<Entry> entries,
        bool extended, bool zstd, int mainPage)
    {
        var path = Path.Combine(folder, "fixture.zim");
        var ordered = entries.Select((entry, index) => (entry, index))
            .OrderBy(x => x.entry.Ns).ThenBy(x => x.entry.Path, StringComparer.Ordinal).ToList();
        var remap = new int[entries.Count];
        for (var i = 0; i < ordered.Count; i++)
            remap[ordered[i].index] = i;
        entries = ordered.Select(x => x.entry with { Redirect = x.entry.Redirect >= 0 ? remap[x.entry.Redirect] : -1 }).ToArray();
        mainPage = remap[mainPage];
        var mimes = entries.Where(e => e.Redirect < 0).Select(e => e.Mime).Distinct().Order().ToArray();
        var clusterCount = entries.Max(e => e.Cluster) + 1;
        using var output = new MemoryStream();
        // 80-byte header, filled in at the end.
        output.Write(new byte[80]);
        foreach (var mime in mimes)
        {
            output.Write(Encoding.UTF8.GetBytes(mime));
            output.WriteByte(0);
        }
        output.WriteByte(0);
        var blobIndexes = new Dictionary<int, uint>();
        for (var c = 0; c < clusterCount; c++)
        {
            var index = 0u;
            for (var k = 0; k < entries.Count; k++)
                if (entries[k].Cluster == c && entries[k].Redirect < 0)
                    blobIndexes[k] = index++;
        }
        var direntOffsets = new List<long>();
        for (var k = 0; k < entries.Count; k++)
        {
            var entry = entries[k];
            direntOffsets.Add(output.Position);
            var extra = new MemoryStream();
            var mimeIndex = entry.Redirect >= 0 ? 0xFFFF : Array.IndexOf(mimes, entry.Mime);
            using (var w = new BinaryWriter(extra, Encoding.UTF8, leaveOpen: true))
            {
                w.Write((ushort)mimeIndex);
                w.Write((byte)0); // extraLen
                w.Write((byte)entry.Ns);
                w.Write(0u); // revision
                if (entry.Redirect >= 0)
                    w.Write((uint)entry.Redirect);
                else
                {
                    w.Write((uint)entry.Cluster);
                    w.Write(blobIndexes[k]);
                }
                w.Write(Encoding.UTF8.GetBytes(entry.Path));
                w.Write((byte)0);
                w.Write(Encoding.UTF8.GetBytes(entry.Title));
                w.Write((byte)0);
            }
            output.Write(extra.ToArray());
        }
        var pathPtrPos = output.Position;
        foreach (var offset in direntOffsets)
            WriteUInt64(output, (ulong)offset);
        var clusterPtrPos = output.Position;
        for (var c = 0; c < clusterCount; c++)
            WriteUInt64(output, 0);
        var clusterOffsets = new ulong[clusterCount];
        for (var c = 0; c < clusterCount; c++)
        {
            clusterOffsets[c] = (ulong)output.Position;
            var blobs = entries.Where(e => e.Cluster == c && e.Redirect < 0).Select(e => e.Blob).ToArray();
            var width = extended ? 8 : 4;
            using var raw = new MemoryStream();
            var offsets = new ulong[blobs.Length + 1];
            offsets[0] = (ulong)(blobs.Length + 1) * (ulong)width;
            for (var i = 0; i < blobs.Length; i++)
                offsets[i + 1] = offsets[i] + (ulong)blobs[i].Length;
            foreach (var offset in offsets)
                WriteOffset(raw, offset, extended);
            foreach (var blob in blobs)
                raw.Write(blob);
            var flag = (byte)((zstd ? 5 : 1) | (extended ? 0x10 : 0));
            output.WriteByte(flag);
            using var compressed = new MemoryStream();
            if (zstd)
            {
                using (var zstdStream = new CompressionStream(compressed, level: 1, bufferSize: 0, leaveOpen: true))
                    zstdStream.Write(raw.ToArray());
            }
            else
            {
                compressed.Write(raw.ToArray());
            }
            output.Write(compressed.ToArray());
        }
        var checksumPos = output.Position;
        output.Write(MD5.HashData(output.ToArray()));
        var all = output.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(all.AsSpan(0), 0x044D495A);
        BinaryPrimitives.WriteUInt16LittleEndian(all.AsSpan(4), 5);
        BinaryPrimitives.WriteUInt16LittleEndian(all.AsSpan(6), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(all.AsSpan(24), (uint)entries.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(all.AsSpan(28), (uint)clusterCount);
        BinaryPrimitives.WriteUInt64LittleEndian(all.AsSpan(32), (ulong)pathPtrPos);
        BinaryPrimitives.WriteUInt64LittleEndian(all.AsSpan(40), ulong.MaxValue);
        BinaryPrimitives.WriteUInt64LittleEndian(all.AsSpan(48), (ulong)clusterPtrPos);
        BinaryPrimitives.WriteUInt64LittleEndian(all.AsSpan(56), 80);
        BinaryPrimitives.WriteUInt32LittleEndian(all.AsSpan(64), (uint)mainPage);
        BinaryPrimitives.WriteUInt32LittleEndian(all.AsSpan(68), uint.MaxValue);
        BinaryPrimitives.WriteUInt64LittleEndian(all.AsSpan(72), (ulong)checksumPos);
        for (var c = 0; c < clusterCount; c++)
            BinaryPrimitives.WriteUInt64LittleEndian(all.AsSpan((int)clusterPtrPos + c * 8), clusterOffsets[c]);
        File.WriteAllBytes(path, all);
        return path;
    }

    private static void WriteUInt64(Stream stream, ulong value)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void WriteOffset(Stream stream, ulong value, bool extended)
    {
        Span<byte> bytes = stackalloc byte[8];
        if (extended)
            BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        else
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)value);
        stream.Write(extended ? bytes : bytes[..4]);
    }
}
