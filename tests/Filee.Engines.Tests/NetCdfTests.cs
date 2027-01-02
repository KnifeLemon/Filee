// NetCDF-3 classic / 64-bit offset reading: dimensions, attributes, coordinate grids, record variables, packed values,
// CSV/XLSX/JSON targets and clean refusal of unsupported or damaged input. Files are built in code; no samples are shipped.

using System.IO.Compression;
using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Core.Presets;

namespace Filee.Engines.Tests;

public class NetCdfTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private async Task<List<string>> ConvertAsync(byte[] bytes, string target, string name = "grid.nc")
    {
        var input = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(input, bytes);
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return job.Outputs.ToList();
    }

    private static byte[] GridFile() => NetCdfTestBuilder.Build(1,
        [("lat", 2), ("lon", 3)], 0,
        [NetCdfTestBuilder.Text("Conventions", "CF-1.8"), NetCdfTestBuilder.IntAttr("version", 7)],
        [
            new NcVar("lat", NetCdfTestBuilder.Float, [0], [NetCdfTestBuilder.Text("units", "degrees_north")], new float[] { 10, 20 }),
            new NcVar("lon", NetCdfTestBuilder.Float, [1], [NetCdfTestBuilder.Text("units", "degrees_east")], new float[] { 100, 110, 120 }),
            new NcVar("temp", NetCdfTestBuilder.Float, [0, 1],
                [
                    NetCdfTestBuilder.Text("units", "K"),
                    NetCdfTestBuilder.FloatAttr("scale_factor", 0.5),
                    NetCdfTestBuilder.FloatAttr("add_offset", 10),
                    NetCdfTestBuilder.FloatAttr("_FillValue", -9999),
                ],
                new float[] { 2, 4, 6, 8, -9999, 12 }),
        ]);

    [Fact]
    public async Task Netcdf_classic_grid_converts_to_json_with_metadata_and_packed_values()
    {
        var output = Assert.Single(await ConvertAsync(GridFile(), "json"));
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken));
        var root = document.RootElement;
        Assert.Equal("NetCDF-3 classic (CDF-1)", root.GetProperty("format").GetString());
        Assert.Equal(2, root.GetProperty("dimensions").GetProperty("lat").GetInt32());
        Assert.Equal(3, root.GetProperty("dimensions").GetProperty("lon").GetInt32());
        Assert.Equal("CF-1.8", root.GetProperty("attributes").GetProperty("Conventions").GetString());
        Assert.Equal(7, root.GetProperty("attributes").GetProperty("version").GetInt32());
        var temp = root.GetProperty("variables").GetProperty("temp");
        Assert.Equal("float", temp.GetProperty("type").GetString());
        Assert.Equal(["lat", "lon"], temp.GetProperty("dimensions").EnumerateArray().Select(e => e.GetString() ?? "").ToArray());
        Assert.Equal("K", temp.GetProperty("attributes").GetProperty("units").GetString());
        var data = temp.GetProperty("data");
        Assert.Equal(11, data[0][0].GetDouble());
        Assert.Equal(13, data[0][2].GetDouble());
        Assert.Equal(JsonValueKind.Null, data[1][1].ValueKind);
        Assert.Equal(16, data[1][2].GetDouble());
        Assert.Equal([10, 20], root.GetProperty("variables").GetProperty("lat").GetProperty("data").EnumerateArray().Select(e => (int)e.GetDouble()));
    }

    [Fact]
    public async Task Netcdf_grid_converts_to_csv_and_xlsx_with_coordinates()
    {
        var csv = await ConvertAsync(GridFile(), "csv");
        Assert.Equal(3, csv.Count);
        var tempCsv = csv.Single(path => Path.GetFileName(path).Contains("temp", StringComparison.OrdinalIgnoreCase));
        var lines = (await File.ReadAllLinesAsync(tempCsv, TestContext.Current.CancellationToken)).Select(line => line.TrimStart('\uFEFF')).ToList();
        Assert.Equal("lat,100,110,120", lines[0]);
        Assert.Equal("10,11,12,13", lines[1]);
        Assert.Equal("20,14,,16", lines[2]);

        var xlsx = Assert.Single(await ConvertAsync(GridFile(), "xlsx"));
        using var zip = ZipFile.OpenRead(xlsx);
        Assert.Contains(zip.Entries, e => e.FullName == "xl/worksheets/sheet3.xml");
        using var workbook = zip.GetEntry("xl/workbook.xml")!.Open();
        using var reader = new StreamReader(workbook);
        var xml = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
        Assert.Contains("name=\"temp\"", xml);
        Assert.Contains("name=\"lat\"", xml);
        Assert.Contains("name=\"lon\"", xml);

        var yaml = Assert.Single(await ConvertAsync(GridFile(), "yaml"));
        var yamlText = await File.ReadAllTextAsync(yaml, TestContext.Current.CancellationToken);
        Assert.Contains("dimensions:", yamlText);
        Assert.Contains("temp:", yamlText);
    }

    [Fact]
    public async Task Netcdf_record_variables_cdf2_and_scalar_types_read_correctly()
    {
        var bytes = NetCdfTestBuilder.Build(2,
            [("time", 0), ("x", 2)], 2,
            [NetCdfTestBuilder.Text("source", "test")],
            [
                new NcVar("time", NetCdfTestBuilder.Int, [0], [], new int[] { 5, 10 }),
                new NcVar("value", NetCdfTestBuilder.Short, [0, 1], [NetCdfTestBuilder.FloatAttr("scale_factor", 0.5)],
                    new short[] { 1, 2, 3, 4 }),
                new NcVar("flag", NetCdfTestBuilder.Byte, [1], [], new sbyte[] { -1, 127 }),
                new NcVar("missing", NetCdfTestBuilder.Short, [1], [], new short[] { -32767, 4 }),
                new NcVar("note", NetCdfTestBuilder.Char, [1], [], new byte[] { (byte)'o', (byte)'k' }),
            ]);
        var output = Assert.Single(await ConvertAsync(bytes, "json", "records.nc"));
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken));
        var root = document.RootElement;
        Assert.Equal("NetCDF-3 64-bit offset (CDF-2)", root.GetProperty("format").GetString());
        Assert.Equal(2, root.GetProperty("dimensions").GetProperty("time").GetInt32());
        var variables = root.GetProperty("variables");
        Assert.Equal([5, 10], variables.GetProperty("time").GetProperty("data").EnumerateArray().Select(e => e.GetInt32()));
        var value = variables.GetProperty("value").GetProperty("data");
        Assert.Equal(0.5, value[0][0].GetDouble());
        Assert.Equal(2.0, value[1][1].GetDouble());
        Assert.Equal([-1, 127], variables.GetProperty("flag").GetProperty("data").EnumerateArray().Select(e => e.GetInt32()));
        Assert.Equal(JsonValueKind.Null, variables.GetProperty("missing").GetProperty("data")[0].ValueKind);
        Assert.Equal(4, variables.GetProperty("missing").GetProperty("data")[1].GetInt32());
        Assert.Equal(["o", "k"], variables.GetProperty("note").GetProperty("data").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task Unsupported_and_damaged_netcdf_inputs_fail_cleanly()
    {
        var valid = GridFile();
        var cases = new byte[][]
        {
            Enumerable.Range(0, 18).Select(i => i == 0 ? (byte)0x89 : (byte)"HDF"[i % 3]).ToArray(),
            [(byte)'C', (byte)'D', (byte)'F', 5, 0, 0, 0, 0],
            [(byte)'C', (byte)'D', (byte)'F', 1, 0, 0],
            valid[..^10],
            [.. valid[..8], 0xff, 0xff, 0xff, 0xff, .. valid[12..]],
        };
        foreach (var bytes in cases)
        {
            var input = Path.Combine(fx.NewFolder(), "bad.nc");
            File.WriteAllBytes(input, bytes);
            var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "json" });
            Assert.Equal(JobState.Failed, job.State);
        }
    }
}
