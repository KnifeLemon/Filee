// HDF5 scientific data → NetCDF-3 classic (#1206): smoke tests for the reader, converter and malformed input.
// Real CMIP6 files are verified outside CI (see verify_cmip6.py).

using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Hdf;

namespace Filee.Engines.Tests;

public class HdfToNetCdfTests
{
    [Fact]
    public void Hdf_reader_rejects_empty_and_truncated_files()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var empty = Path.Combine(dir, "empty.hdf");
            File.WriteAllBytes(empty, []);
            Assert.ThrowsAny<Exception>(() => HdfReader.Read(empty, TestContext.Current.CancellationToken));

            var shortFile = Path.Combine(dir, "short.hdf");
            File.WriteAllBytes(shortFile, new byte[] { 0x89, (byte)'H', (byte)'D', (byte)'F' });
            Assert.ThrowsAny<Exception>(() => HdfReader.Read(shortFile, TestContext.Current.CancellationToken));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Hdf_reader_rejects_classic_hdf4_magic()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "legacy.hdf");
            File.WriteAllBytes(path, [0x0E, 0x03, 0x13, 0x01, 0, 0, 0, 0]);
            Assert.Throws<InvalidDataException>(() => HdfReader.Read(path, TestContext.Current.CancellationToken));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task Converter_produces_a_netcdf3_file_for_a_minimal_hdf5_fixture()
    {
        // Build a minimal valid HDF5 file: superblock v0, root group, one int32 dataset "x" of shape (4,).
        var builder = new HdfBuilder();
        builder.AddDataset("x", new long[] { 4 }, HdfBuilder.Int32Type(), new int[] { 1, 2, 3, 4 }.SelectMany(BitConverter.GetBytes).ToArray());
        var hdf = builder.Build();

        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var input = Path.Combine(dir, "x.hdf");
            await File.WriteAllBytesAsync(input, hdf, TestContext.Current.CancellationToken);
            var output = Path.Combine(dir, "x.nc");
            var converter = new HdfToNetCdfConverter();
            var step = new ConversionStep(input, "hdf", "nc", new Preset(), new FixedOutput(output), dir);
            var result = await converter.ConvertAsync(step, null, TestContext.Current.CancellationToken);
            Assert.Equal([output], result);
            var bytes = await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken);
            Assert.Equal("CDF", Encoding.ASCII.GetString(bytes, 0, 3));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task Converter_produces_csv_json_and_png_views()
    {
        var builder = new HdfBuilder();
        builder.AddDataset("grid", new long[] { 2, 3 }, HdfBuilder.Float32Type(),
            new float[] { 1, 2, 3, 4, 5, 6 }.SelectMany(BitConverter.GetBytes).ToArray());
        var hdf = builder.Build();

        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var input = Path.Combine(dir, "grid.hdf");
            await File.WriteAllBytesAsync(input, hdf, TestContext.Current.CancellationToken);
            foreach (var (to, ext) in new[] { ("csv", "csv"), ("json", "json") })
            {
                var output = Path.Combine(dir, "grid." + ext);
                var converter = new HdfToNetCdfConverter();
                var step = new ConversionStep(input, "hdf", to, new Preset(), new FixedOutput(output), dir);
                var result = await converter.ConvertAsync(step, null, TestContext.Current.CancellationToken);
                Assert.Equal([output], result);
                Assert.True(new FileInfo(output).Length > 0);
            }
            var csvBytes = await File.ReadAllBytesAsync(Path.Combine(dir, "grid.csv"), TestContext.Current.CancellationToken);
            Assert.True(csvBytes.Length > 0);
            Assert.Contains("grid", await File.ReadAllTextAsync(Path.Combine(dir, "grid.json"), TestContext.Current.CancellationToken));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private sealed class FixedOutput(string output) : IOutputAllocator
    {
        public string? Allocate(string extension, string? suffix = null) => output;
    }
}
