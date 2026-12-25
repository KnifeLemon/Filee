// Pictures, shapes and text boxes in XLS: the records are checked against [MS-XLS] and [MS-ODRAW] by a walk of their
// own here (lengths, CONTINUE records, shape ids and their clusters, the picture store), and what Filee's reader reads of
// the files is compared with what was written.

using System.Buffers.Binary;
using System.Text;
using Filee.Engines.Documents;
using Filee.Engines.Office;
using Filee.Engines.Office.OfficeArt;
using Filee.Engines.Office.Sheets;
using Filee.Engines.Slides;
using SkiaSharp;

namespace Filee.Engines.Tests;

public partial class SheetConversionTests
{
    /// <summary>A record of the workbook's stream.</summary>
    private sealed record Biff(int Id, byte[] Data);

    private static int Int(byte[] data, int at) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));

    private static int Word(byte[] data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));

    /// <summary>The stream's substreams from BOF to EOF: the globals first, then the sheets.</summary>
    private static List<List<Biff>> Substreams(string path)
    {
        var stream = XlsFile.Open(path, Cancel).Stream;
        var parts = new List<List<Biff>>();
        for (var at = 0; at + 4 <= stream.Length;)
        {
            var (id, length) = (Word(stream, at), Word(stream, at + 2));
            Assert.InRange(length, 0, 8224);
            if (id == 0x0809)
                parts.Add([]);
            if (id == 0 && length == 0)
                break; // the sector's rest
            parts[^1].Add(new Biff(id, stream[(at + 4)..(at + 4 + length)]));
            at += 4 + length;
        }
        Assert.All(parts, part => Assert.Equal(0x000A, part[^1].Id));
        return parts;
    }

    /// <summary>An OfficeArt record with its children, whose lengths have to fill it exactly.</summary>
    private sealed record Art(int Version, int Instance, int Type, int Start, byte[] Data, List<Art> Children)
    {
        public int End => Start + 8 + Data.Length;
        public IEnumerable<Art> All => Children.SelectMany(c => c.All).Prepend(this);
        public Art One(int type) => Assert.Single(Children, c => c.Type == type);
    }

    private static List<Art> Arts(byte[] data, int start, int end)
    {
        var all = new List<Art>();
        while (start < end)
        {
            var (head, type, length) = (Word(data, start), Word(data, start + 2), Int(data, start + 4));
            Assert.InRange(length, 0, end - start - 8);
            all.Add(new Art(head & 0xF, head >> 4, type, start, data[(start + 8)..(start + 8 + length)], (head & 0xF) == 0xF ? Arts(data, start + 8, start + 8 + length) : []));
            start += 8 + length;
        }
        return all;
    }

    /// <summary>The data of a kind of record that goes on in CONTINUE records right after it.</summary>
    private static byte[] Joined(List<Biff> part, int id)
    {
        var data = new List<byte>();
        var on = false;
        foreach (var record in part)
        {
            on = record.Id == id || on && record.Id == 0x003C;
            if (on)
                data.AddRange(record.Data);
        }
        return [.. data];
    }

    /// <summary>Checks the drawings of a workbook against the specifications; gives each sheet's shapes and the store's entries.</summary>
    private static (List<List<Art>> Shapes, List<Art> Store) CheckDrawings(string path)
    {
        var parts = Substreams(path);
        var group = Assert.Single(Arts(Joined(parts[0], 0x00EB), 0, Joined(parts[0], 0x00EB).Length));
        Assert.Equal(0xF000, group.Type);
        var ids = group.One(0xF006).Data;
        var clusters = Enumerable.Range(0, (ids.Length - 16) / 8).Select(i => (Drawing: Int(ids, 16 + i * 8), Used: Int(ids, 20 + i * 8))).ToList();
        Assert.Equal(clusters.Count + 1, Int(ids, 4)); // cidcl
        var store = group.Children.FirstOrDefault(c => c.Type == 0xF001);
        if (store is not null)
            Assert.Equal(store.Children.Count, store.Instance);

        var sheets = new List<List<Art>>();
        var used = new List<int>(); // shape ids
        var references = new Dictionary<int, int>();
        var drawings = 0;
        foreach (var part in parts.Skip(1))
        {
            var bytes = Joined(part, 0x00EC);
            if (bytes.Length == 0)
            {
                sheets.Add([]);
                continue;
            }
            drawings++;
            var drawing = Assert.Single(Arts(bytes, 0, bytes.Length));
            Assert.Equal(0xF002, drawing.Type);
            var all = drawing.One(0xF003).Children;
            Assert.All(all, shape => Assert.Equal(0xF004, shape.Type));
            var own = all.Select(shape => Int(shape.One(0xF00A).Data, 0)).ToList();
            var fdg = drawing.One(0xF008);
            Assert.Equal((drawings, own.Count, own[^1]), (fdg.Instance, Int(fdg.Data, 0), Int(fdg.Data, 4)));
            Assert.Equal(own.Order(), own);
            Assert.All(own, id => Assert.Equal(drawings, clusters[id / 1024 - 1].Drawing)); // clusters start at 1024
            used.AddRange(own);

            // Every shape but the group's own has an anchor and an OBJ record right after its client data.
            var shapes = all.Skip(1).ToList();
            var at = 0;
            var (objects, texts) = (new List<int>(), 0);
            for (var i = 0; i < part.Count; i++)
            {
                var record = part[i];
                if (record.Id == 0x00EC || record.Id == 0x003C && part[i - 1].Id is 0x00EC or 0x003C && !IsText(part, i))
                    at += record.Data.Length;
                if (record.Id == 0x005D)
                {
                    Assert.Equal(shapes[objects.Count].One(0xF011).End, at);
                    Assert.Equal(18, shapes[objects.Count].One(0xF010).Data.Length);
                    Assert.Equal((0x15, 0x12), (Word(record.Data, 0), Word(record.Data, 2)));
                    objects.Add(Word(record.Data, 6));
                    // The records in it end with ftEnd at the end of its data.
                    var end = 0;
                    while (Word(record.Data, end) != 0)
                        end += 4 + Word(record.Data, end + 2);
                    Assert.Equal(record.Data.Length, end + 4);
                }
                else if (record.Id == 0x01B6)
                {
                    var (characters, runs) = (Word(record.Data, 10), Word(record.Data, 12));
                    var next = part.Skip(i + 1).TakeWhile(r => r.Id == 0x003C).ToList();
                    var text = next.TakeWhile((_, n) => n * 4111 < characters).ToList();
                    Assert.Equal(characters, text.Sum(r => (r.Data.Length - 1) / 2));
                    Assert.All(text, r => Assert.Equal(1, r.Data[0]));
                    var formats = next.Skip(text.Count).SelectMany(r => r.Data).ToArray();
                    Assert.Equal(runs, formats.Length);
                    Assert.True(runs >= 16 && runs % 8 == 0);
                    Assert.Equal((0, characters), (Word(formats, 0), Word(formats, runs - 8)));
                    Assert.Equal(shapes[objects.Count - 1].One(0xF00D).End, at);
                    texts++;
                }
            }
            Assert.Equal(shapes.Count, objects.Count);
            Assert.Equal(objects.Count, objects.Distinct().Count());
            Assert.Equal(shapes.Count(s => s.Children.Exists(c => c.Type == 0xF00D)), texts);
            // Notes point at their boxes.
            Assert.All(part.Where(r => r.Id == 0x001C), note => Assert.Contains(Word(note.Data, 6), objects));

            foreach (var table in shapes.Select(s => s.One(0xF00B)))
            {
                // Properties in order, their complex data filling the rest.
                var pids = Enumerable.Range(0, table.Instance).Select(i => Word(table.Data, i * 6)).ToList();
                Assert.Equal(pids.Select(p => p & 0x3FFF).Distinct().Order(), pids.Select(p => p & 0x3FFF));
                Assert.Equal(table.Data.Length, table.Instance * 6 + pids.Select((p, i) => (p & 0x8000) != 0 ? Int(table.Data, i * 6 + 2) : 0).Sum());
                foreach (var (p, i) in pids.Select((p, i) => (p, i)).Where(p => (p.p & 0x4000) != 0))
                    references[Int(table.Data, i * 6 + 2)] = references.GetValueOrDefault(Int(table.Data, i * 6 + 2)) + 1;
            }
            sheets.Add(shapes);
        }
        // One more than the last id, which the notes' drawings have had so far too; the specification asks for the last one.
        Assert.Equal((used.Max() + 1, used.Count, drawings), (Int(ids, 0), Int(ids, 8), Int(ids, 12)));
        Assert.Equal(used.Count, used.Distinct().Count());
        foreach (var (cluster, i) in clusters.Select((c, i) => (c, i)))
            Assert.Equal(cluster.Used, used.Count(id => id / 1024 == i + 1));

        // The entries of the store: the picture in each, as often used as they say.
        foreach (var (entry, i) in (store?.Children ?? []).Select((e, i) => (e, i)))
        {
            Assert.Equal((2, 0xF007), (entry.Version, entry.Type));
            var blip = Assert.Single(Arts(entry.Data, 36, entry.Data.Length));
            Assert.Equal(8 + blip.Data.Length, Int(entry.Data, 20));
            Assert.Equal(references.GetValueOrDefault(i + 1), Int(entry.Data, 24));
            Assert.Equal(entry.Data[2..18], blip.Data[..16]);
        }
        Assert.All(references.Keys, number => Assert.InRange(number, 1, store?.Children.Count ?? 0));
        return (sheets, store?.Children ?? []);
    }

    /// <summary>Whether a CONTINUE record belongs to a TXO.</summary>
    private static bool IsText(List<Biff> part, int at)
    {
        while (part[at].Id == 0x003C)
            at--;
        return part[at].Id == 0x01B6;
    }

    /// <summary>A picture no packing makes small.</summary>
    private static byte[] Noise(int side)
    {
        var random = new Random(7);
        using var bitmap = new SKBitmap(side, side);
        for (var y = 0; y < side; y++)
            for (var x = 0; x < side; x++)
                bitmap.SetPixel(x, y, new SKColor((uint)random.Next() | 0xFF000000));
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static SheetComment Note(int row, string text) => new(row, 0, text) { Author = "Ann" };

    [Fact]
    public void The_drawing_records_of_xls_are_as_specified()
    {
        var (noise, quarters) = (Noise(120), Quarters());
        Assert.True(noise.Length > 3 * 8224);
        var many = Enumerable.Range(0, 2100).Select(i => (SheetDrawing)new SheetShape("rect", i % 25, 1, i % 40, 0, 6, 6) { Fill = SKColors.Red, Name = "Box " + i });
        // An outline and a text that are longer than a record.
        var long1 = new SheetShape("rect", 1, 1, 0, 0, 100, 100)
        {
            Line = SKColors.Black,
            Geometry = (w, h) =>
            {
                var path = new SKPath();
                path.MoveTo(0, 0);
                for (var i = 1; i <= 3000; i++)
                    path.LineTo((float)(w * i / 3000), (float)(h * (i % 2)));
                return new GeometryResult([new SlidePath(path, PathFill.None)], null);
            },
        };
        var text = string.Concat(Enumerable.Range(0, 2000).Select(i => $"word{i} "));
        var long2 = new SheetShape("rect", 1, 1, 0, 0, 100, 100)
        {
            Text = Words(new ShapeParagraph([.. text.Chunk(6).Select((c, i) => new CellRun(new string(c)) { Bold = i % 2 == 0 })], CellAlign.Left)),
        };
        var book = DrawnBook([new SheetPicture(noise, 1, 1, 0, 0, 50, 50), new SheetPicture(quarters, 5, 1, 0, 0, 50, 50), new SheetPicture([.. quarters], 9, 1, 0, 0, 50, 50), long1, long2, .. many]);
        book.Sheets[0].Comments.AddRange([Note(1, "One"), Note(2, "Two")]);
        book.Sheets[1].Comments.Add(Note(3, "Three"));
        var third = new Worksheet("Third");
        third.Set(0, 0, new SheetCell("", CellStyle.Default) { Picture = new CellPicture(quarters, 80, 40) });
        third.Drawings.Add(new SheetShape("ellipse", 3, 1, 0, 0, 50, 50) { Picture = new PictureFill(new SlideImage(quarters), SKRect.Empty, SKRect.Empty) });
        book.Sheets.Add(third);

        var path = Save(book, "xls");
        var (sheets, store) = CheckDrawings(path);

        Assert.Equal([5 + 2100 + 2, 1, 2], sheets.Select(s => s.Count));
        // One stored picture for its copies on all sheets.
        Assert.Equal(2, store.Count);
        Assert.Equal([1, 4], store.Select(e => Int(e.Data, 24)));
        var blip = Arts(store[0].Data, 36, store[0].Data.Length)[0];
        Assert.Equal(noise, blip.Data[17..]);

        var back = ReadWhole(path);
        Assert.Null(SpreadsheetConverter.NotKept(back, "xls", 0));
        Assert.Equal(2105, back.Sheets[0].Drawings.Count);
        Assert.Equal("Box 2099", back.Sheets[0].Drawings[^1].Name);
        Assert.Equal(noise, Assert.IsType<SheetPicture>(back.Sheets[0].Drawings[0]).Data);
        var read = Assert.IsType<SheetShape>(back.Sheets[0].Drawings[4]).Text!.Paragraphs[0].Runs;
        Assert.Equal(text, string.Concat(read.Select(r => r.Text)));
        Assert.Equal((text.Length + 5) / 6, read.Count);
        Assert.Equal(["One", "Two"], back.Sheets[0].Comments.Select(c => c.Text));
        Assert.Equal(["Three"], back.Sheets[1].Comments.Select(c => c.Text));
        // What was read is written the same way.
        CheckDrawings(Save(back, "xls"));
    }

    [Fact]
    public void Every_preset_shape_looks_the_same_in_xls()
    {
        var names = PresetShapes.Names.Order(StringComparer.Ordinal).ToList();
        var bad = new List<string>();
        foreach (var chunk in names.Chunk(24))
        {
            var book = DrawnBook([.. chunk.Select((name, i) => new SheetShape(name, i / 4 * 5, 1, 5 + i % 4 * 95, 4, 80, 50) { Fill = SKColors.Orange, Line = SKColors.Navy, LineWidth = 1, Name = name })]);
            book.Sheets[0].PageSetup = new SheetPageSetup { FitToPage = true };
            var path = Save(book, "xls");
            CheckDrawings(path);
            var back = ReadWhole(path);
            Assert.Equal(chunk, back.Sheets[0].Drawings.Select(d => d.Name));
            var difference = Difference(book, back);
            if (difference > 0.02)
            {
                bad.Add($"{string.Join(' ', chunk)}: {difference:P1}");
                using var one = Printed(book);
                using var two = Printed(back);
                Keep(one, $"presets {chunk[0]} a");
                Keep(two, $"presets {chunk[0]} b");
            }
        }
        Assert.Empty(bad);
    }

    [Theory]
    [InlineData("roundRect", "adj", 5_000)]
    [InlineData("triangle", "adj", 80_000)]
    [InlineData("parallelogram", "adj", 60_000)]
    [InlineData("homePlate", "adj", 70_000)]
    [InlineData("chevron", "adj", 30_000)]
    [InlineData("rightArrow", "adj2", 90_000)]
    [InlineData("leftArrow", "adj1", 20_000)]
    [InlineData("upArrow", "adj2", 20_000)]
    [InlineData("downArrow", "adj1", 80_000)]
    [InlineData("wedgeRectCallout", "adj1", 40_000)] // written as an outline
    [InlineData("cube", "adj", 60_000)] // written as a picture
    public void Adjusted_shapes_look_the_same_in_xls(string preset, string adjust, int value)
    {
        var book = DrawnBook(
            new SheetShape(preset, 1, 1, 5, 3, 120, 50) { Fill = SKColors.Gold, Line = SKColors.Navy, Adjust = new Dictionary<string, string> { [adjust] = $"val {value}" }, Text = Words(Line("Inside")) },
            new SheetShape(preset, 8, 1, 5, 3, 50, 120) { Fill = SKColors.Gold, Line = SKColors.Navy, Adjust = new Dictionary<string, string> { [adjust] = $"val {value}" }, Rotation = 30 });
        var back = ReadWhole(Save(book, "xls"));
        var pictured = preset == "cube";
        Assert.Equal(pictured ? ["notice.sheets_left_out.shape_details"] : [], SpreadsheetConverter.NotKept(book, "xls", 0)?.Parts.Select(p => p.Key) ?? []);
        Assert.All(back.Sheets[0].Drawings, d => Assert.Equal(pictured, d is SheetPicture));
        if (pictured)
            Assert.Equal("Inside", back.Sheets[0].Drawings[0].Description);
        else
            Assert.Equal("Inside", Assert.IsType<SheetShape>(back.Sheets[0].Drawings[0]).Text!.Paragraphs[0].Runs[0].Text);
        var difference = Difference(book, back);
        if (difference >= 0.05)
        {
            using var one = Printed(book);
            using var two = Printed(back);
            Keep(one, $"adjusted {preset} a");
            Keep(two, $"adjusted {preset} b");
        }
        Assert.True(difference < 0.05, $"{difference:P1} of the page is another");
    }

    [Fact]
    public void Fills_and_lines_come_back_from_xls()
    {
        var stops = new GradientStop[] { new(0, SKColors.Red), new(0.3f, SKColors.Yellow), new(1, SKColors.Blue) };
        var drawings = new SheetDrawing[]
        {
            new SheetShape("rect", 1, 1, 5, 3, 120, 50) { Gradient = new GradientFill(stops, GradientShape.Linear, 45, true, SKRect.Empty), Line = new SKColor(0, 0, 255, 100), LineWidth = 4 },
            new SheetShape("rect", 6, 1, 5, 3, 120, 50) { Gradient = new GradientFill(stops, GradientShape.Rectangle, 0, false, new SKRect(0.5f, 0.5f, 0.5f, 0.5f)), Rotation = 20 },
            new SheetShape("rect", 11, 1, 5, 3, 120, 50) { Fill = new SKColor(10, 200, 30, 77), Line = SKColors.Black, Dash = [8, 3, 1, 3], LineWidth = 2.25 },
        };
        var back = ReadWhole(Save(DrawnBook(drawings), "xls")).Sheets[0].Drawings.Cast<SheetShape>().ToList();

        Assert.Equal(GradientShape.Linear, back[0].Gradient!.Shape);
        Assert.Equal(45, back[0].Gradient!.Angle, 3);
        Assert.True(back[0].Gradient!.Scaled);
        Assert.Equal(stops.Select(s => (Math.Round(s.Position, 3), s.Color)), back[0].Gradient!.Stops.Select(s => (Math.Round(s.Position, 3), s.Color)));
        Assert.Equal((new SKColor(0, 0, 255, 100), 4), (back[0].Line!.Value, back[0].LineWidth));
        Assert.Equal(GradientShape.Rectangle, back[1].Gradient!.Shape);
        Assert.Equal(stops.Select(s => (Math.Round(s.Position, 3), s.Color)), back[1].Gradient!.Stops.Select(s => (Math.Round(s.Position, 3), s.Color)));
        Assert.Null(back[1].Line);
        Assert.Equal((new SKColor(10, 200, 30, 77), 2.25), (back[2].Fill!.Value, back[2].LineWidth));
        Assert.Equal([8, 3, 1, 3], back[2].Dash!);
    }

    [Fact]
    public void Charts_are_pictures_in_xls_and_counted()
    {
        var book = DrawnBook(new SheetChart(ChartOf(true, "bars"), 1, 1, 5, 3, 260, 160) { Name = "Sales" });
        var back = ReadWhole(Save(book, "xls"));
        Assert.Equal([new("notice.sheets_left_out.charts_pictured", 1)], SpreadsheetConverter.NotKept(book, "xls", 0)!.Parts);
        Assert.Equal("Sales", Assert.IsType<SheetPicture>(Assert.Single(back.Sheets[0].Drawings)).Name);
        Assert.True(Difference(book, back) < 0.1);
    }

    [Fact]
    public void Drawings_beyond_the_sheet_of_xls_are_left_out_and_counted()
    {
        var book = DrawnBook(
            new SheetPicture(Quarters(), 70_000, 1, 0, 0, 50, 50),
            new SheetShape("rect", 1, 300, 0, 0, 50, 50) { Fill = SKColors.Red },
            new SheetShape("rect", 1, 1, 0, 0, 50, 50) { Fill = SKColors.Red });
        Assert.Single(ReadWhole(Save(book, "xls")).Sheets[0].Drawings);
        Assert.Equal(["notice.renderer_left_out.pictures", "notice.renderer_left_out.shapes_left_out"], SpreadsheetConverter.NotKept(book, "xls", 0)!.Parts.Select(p => p.Key).Order());
    }

    /// <summary>A shape's records: its type, FSP flags, properties and anchor, with client data for the OBJ record after it.</summary>
    private static byte[] Sp(int type, int id, int flags, OfficeArtPropertyTable? table, byte[] anchor, byte[]? space = null) => OfficeArtWriter.Container(0xF004,
    [
        .. space is null ? [] : OfficeArtWriter.Record(1, 0, 0xF009, space), .. OfficeArtWriter.Record(2, type, 0xF00A, [.. OfficeArtWriter.U32(id), .. OfficeArtWriter.U32(flags)]),
        .. table?.ToRecord() ?? [], .. anchor, .. anchor.Length > 0 ? OfficeArtWriter.Record(0, 0, 0xF011, []) : [],
    ]);

    /// <summary>Whole numbers of 32 bits.</summary>
    private static byte[] Four(params int[] numbers) => [.. numbers.SelectMany(OfficeArtWriter.U32)];

    /// <summary>What Filee doesn't write itself: groups in groups, colours by index and of other colours, WordArt, controls, embedded objects, metafiles.</summary>
    [Fact]
    public async Task Groups_and_the_other_objects_of_excel_are_read_from_xls()
    {
        static byte[] OnSheet(int left, int top, int right, int bottom) => OfficeArtWriter.Record(0, 0, 0xF010, [.. new[] { 0, left, 0, top, 0, right, 0, bottom, 0 }.SelectMany(OfficeArtWriter.U16)]);
        static byte[] InGroup(int left, int top, int right, int bottom) => OfficeArtWriter.Record(0, 0, 0xF00F, Four(left, top, right, bottom));
        static OfficeArtPropertyTable Table(params (int Pid, uint Value)[] values)
        {
            var table = new OfficeArtPropertyTable();
            foreach (var (pid, value) in values)
                table.Set(pid, value);
            return table;
        }
        var wordArt = Table();
        wordArt.Text(0xC0, "Big words");
        byte[][] shapes =
        [
            OfficeArtWriter.Container(0xF003,
            [
                .. Sp(0, 1025, 0x201, null, OnSheet(1, 1, 5, 11), Four(0, 0, 1000, 1000)),
                .. Sp(1, 1026, 0xA02, Table((0x181, 0x0800000A)), InGroup(0, 0, 500, 500)), // the palette's red
                .. OfficeArtWriter.Container(0xF003,
                [
                    .. Sp(0, 1027, 0x203, null, InGroup(500, 500, 1000, 1000), Four(100, 100, 300, 300)),
                    .. Sp(3, 1028, 0xA02, Table((0x181, 0x00FF0000), (0x1C0, 0x100001F0 | 0x800000)), InGroup(200, 100, 300, 300)), // its line half as light as its fill
                ]),
            ]),
            Sp(144, 1029, 0xA00, wordArt, OnSheet(1, 12, 3, 14)),
            Sp(201, 1030, 0xA00, null, OnSheet(1, 15, 3, 16)),
            Sp(75, 1031, 0xA10, Table((0x104, 0x1)), OnSheet(1, 17, 3, 19)),
            Sp(12, 1032, 0xA00, Table((0x182, 0x8000)), OnSheet(4, 17, 6, 19)),
        ];
        var drawing = OfficeArtWriter.Container(0xF002, [.. OfficeArtWriter.Record(0, 1, 0xF008, Four(9, 1032)), .. OfficeArtWriter.Container(0xF003, [.. Sp(0, 1024, 5, null, [], new byte[16]), .. shapes.SelectMany(s => s)])]);
        var file = new BiffBuilder(8);
        var store = new OfficeArtBlipStore();
        Assert.Equal(1, store.Use(Quarters()));
        file.Globals.Add((0x00EB, OfficeArtWriter.Container(0xF000, store.ToRecord())));
        var sheet = file.Sheet("S").Number(0, 0, 1);
        int[] kinds = [0, 2, 0, 3, 0x1E, 0x0B, 8, 0x1E];
        var at = 0;
        foreach (var (data, i) in Arts(drawing, 0, drawing.Length)[0].All.Where(a => a.Type == 0xF011).Select((a, i) => (a, i)))
        {
            // A shape goes on in a CONTINUE record after OBJ in some files.
            sheet.Record(i is 4 or 7 ? 0x003C : 0x00EC, drawing[at..data.End]);
            at = data.End;
            // The picture is an embedded object's: ftPictFmla.
            sheet.Record(0x005D, [.. OfficeArtWriter.U16(0x15), .. OfficeArtWriter.U16(0x12), .. OfficeArtWriter.U16(kinds[i]), .. OfficeArtWriter.U16(i + 1), .. OfficeArtWriter.U16(0x11), .. new byte[12],
                .. kinds[i] == 8 ? (byte[])[7, 0, 2, 0, 0xFF, 0xFF, 8, 0, 2, 0, 1, 0, 9, 0, 2, 0, 0, 0] : [], 0, 0, 0, 0]);
        }
        var path = file.Save(Path.Combine(fx.NewFolder(), "book.xls"));

        var drawings = ReadWhole(path).Sheets[0].Drawings;
        Assert.Equal(5, drawings.Count);
        var (red, blue, words, star) = (Assert.IsType<SheetShape>(drawings[0]), Assert.IsType<SheetShape>(drawings[1]), Assert.IsType<SheetShape>(drawings[2]), Assert.IsType<SheetShape>(drawings[4]));
        Assert.Equal(("rect", (0.0, 0.0, 0.5, 0.5), SKColors.Red), (red.Preset, red.Part!.Value, red.Fill!.Value));
        Assert.Equal(("ellipse", (0.75, 0.5, 1.0, 1.0), SKColors.Blue, new SKColor(0, 0, 128)), (blue.Preset, blue.Part!.Value, blue.Fill!.Value, blue.Line!.Value));
        Assert.Equal((1, 1, 11, 5), (red.Row, red.Column, red.To!.Value.Row, red.To.Value.Column));
        Assert.Equal("Big words", words.Text!.Paragraphs[0].Runs[0].Text);
        Assert.IsType<SheetPicture>(drawings[3]);
        Assert.Equal(("star5", new SKColor(255, 255, 255, 128)), (star.Preset, star.Fill!.Value));
        Assert.Equal(["notice.renderer_left_out.form_controls", "notice.renderer_left_out.objects", "notice.renderer_left_out.wordart"], (await Convert(path, "xlsx"))!.Parts.Select(p => p.Key).Order());
        Assert.Equal("text along a path", XlsLayout.FirstObject(path));
    }

    [Fact]
    public void Metafiles_stay_metafiles_in_xls()
    {
        // An EMF of a header and an end, and a WMF with its placeable header.
        byte[] emf = [.. Four(1, 88, 0, 0, 100, 50, 0, 0, 2646, 1323), .. " EMF"u8, .. Four(0x10000, 108, 2), 1, 0, 0, 0, .. Four(0, 0, 0, 1920, 1080, 508, 286), .. Four(14, 20, 0, 0, 20)];
        byte[] placed = [0xD7, 0xCD, 0xC6, 0x9A, 0, 0, 0, 0, 0, 0, 0xA0, 5, 0xD0, 2, 0xA0, 5, 0, 0, 0, 0, 0, 0];
        for (var i = 0; i < 20; i += 2)
            (placed[20], placed[21]) = ((byte)(placed[20] ^ placed[i]), (byte)(placed[21] ^ placed[i + 1]));
        byte[] wmf = [.. placed, 1, 0, 9, 0, 0, 3, 12, 0, 0, 0, 0, 0, 3, 0, 0, 0, 0, 0, 3, 0, 0, 0, 0, 0];
        var path = Save(DrawnBook(new SheetPicture(emf, 1, 1, 0, 0, 100, 50), new SheetPicture(wmf, 8, 1, 0, 0, 100, 50)), "xls");

        var (_, store) = CheckDrawings(path);
        Assert.Equal([2, 3], store.Select(e => e.Instance)); // msoblipEMF, msoblipWMF
        var back = ReadWhole(path).Sheets[0].Drawings.Cast<SheetPicture>().ToList();
        Assert.Equal(emf, back[0].Data);
        Assert.Equal(wmf, back[1].Data);
        Assert.Equal("EMF and WMF pictures", XlsLayout.FirstObject(path));
        Assert.Empty(Read(path).Sheets[0].Drawings);
    }

    /// <summary>What isn't drawn on paper is named for the printer: the workbook then goes to another program.</summary>
    [Fact]
    public void The_printer_draws_the_drawings_of_xls_or_names_them()
    {
        string? First(params SheetDrawing[] drawings) => XlsLayout.FirstObject(Save(DrawnBook(drawings), "xls"));
        Assert.Null(First(Kind("shapes")));
        Assert.Null(First([.. Kind("picture"), .. Kind("a picture in a shape"), .. Kind("text"), .. Kind("an outline of its own")]));
        Assert.Equal("gradient fills", First(Kind("a gradient")));
        Assert.Equal("arrowheads", First(Kind("lines")));
        Assert.Null(First(new SheetShape("line", 1, 1, 0, 0, 50, 50) { Line = SKColors.Red, Tail = new LineEnd(LineEndKind.Arrow), NotPrinted = true }));
        Assert.Null(First(new SheetShape("line", 1, 1, 0, 0, 50, 50) { Line = SKColors.Red, Tail = new LineEnd(LineEndKind.Arrow), Hidden = true }));

        // Documents place a picture by its size.
        var size = Read(Save(DrawnBook(Kind("turned")), "xls")).Sheets[0].Drawings[0].Size!.Value;
        Assert.Equal((120, 60), (Math.Round(size.Width), Math.Round(size.Height)));

        // The same page from the file as another spreadsheet reads it and as the printer does.
        var path = Save(DrawnBook([.. Kind("shapes")]), "xls");
        Assert.Equal(0, Difference(ReadWhole(path), Read(path)));
    }

    /// <summary>Damaged records: read without an exception but for the ones that say the file is damaged, in short time.</summary>
    [Fact]
    public void Damaged_drawings_in_xls_do_no_harm()
    {
        var book = DrawnBook([.. Kind("picture"), .. Kind("shapes"), .. Kind("a gradient"), .. Kind("a picture in a shape"), .. Kind("an outline of its own"), .. Kind("text")]);
        book.Sheets[0].Comments.Add(Note(1, "One"));
        var stream = XlsFile.Open(Save(book, "xls"), Cancel).Stream;
        var places = new List<(int Start, int Length)>();
        for (var at = 0; at + 4 <= stream.Length && (Word(stream, at) != 0 || Word(stream, at + 2) != 0); at += 4 + Word(stream, at + 2))
        {
            if (Word(stream, at) is 0x00EB or 0x00EC or 0x005D or 0x01B6 or 0x003C && Word(stream, at + 2) > 0)
                places.Add((at + 4, Word(stream, at + 2)));
        }
        var (random, folder) = (new Random(11), fx.NewFolder());
        var read = 0;
        for (var round = 0; round < 400; round++)
        {
            var damaged = stream.ToArray();
            for (var i = 0; i <= round % 6; i++)
            {
                var (start, length) = places[random.Next(places.Count)];
                var at = start + random.Next(Math.Min(length, 400));
                damaged[at] = (round % 3) switch { 0 => 0xFF, 1 => (byte)random.Next(256), _ => (byte)(damaged[at] ^ 1 << random.Next(8)) };
            }
            var path = Path.Combine(folder, $"damaged {round}.xls");
            File.WriteAllBytes(path, damaged); // a bare BIFF stream, which the reader takes too
            try
            {
                var back = ReadWhole(path);
                read++;
                if (round % 20 == 0)
                    CheckDrawings(Save(back, "xls"));
                XlsLayout.FirstObject(path);
            }
            catch (InvalidDataException) { }
        }
        Assert.InRange(read, 300, 400);
    }

    [Fact]
    public void Md4_is_the_one_of_the_standard()
    {
        // The vectors of RFC 1320.
        Assert.Equal("31D6CFE0D16AE931B73C59D7E0C089C0", System.Convert.ToHexString(OfficeArtBlipStore.Md4([])));
        Assert.Equal("A448017AAF21D8525FC10AE87AA6729D", System.Convert.ToHexString(OfficeArtBlipStore.Md4("abc"u8)));
        Assert.Equal("E33B4DDC9C38F2199C3E7B164FCC0536", System.Convert.ToHexString(OfficeArtBlipStore.Md4(Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("1234567890", 8))))));
    }
}
