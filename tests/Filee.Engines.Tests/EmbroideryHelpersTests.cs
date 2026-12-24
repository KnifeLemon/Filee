// Strict trim and split-stitch helper tests adapted from Embrocad's src/parser/helpers.test.ts.

using Filee.Engines.Embroidery;
using static Filee.Engines.Embroidery.EmbroideryHelpers;
using static Filee.Engines.Embroidery.EmbroideryStitchTools;

namespace Filee.Engines.Tests;

public class EmbroideryHelpersTests
{
    private static float[] Build((int X, int Y, EmbroideryCommand Command)[] triples)
    {
        var data = new float[triples.Length * StitchStride];
        for (var i = 0; i < triples.Length; i++)
        {
            data[i * StitchStride] = triples[i].X;
            data[i * StitchStride + 1] = triples[i].Y;
            data[i * StitchStride + 2] = (int)triples[i].Command;
        }
        return data;
    }

    private static EmbroideryCommand[] Commands(float[] data, int count) =>
        Enumerable.Range(0, count).Select(i => (EmbroideryCommand)data[i * StitchStride + 2]).ToArray();

    [Fact]
    public void InterpolateTrims_Promotes_A_Jump_Run_With_A_Trim_At_The_Run_Start()
    {
        var input = Build([(0, 0, EmbroideryCommand.Stitch), (10, 0, EmbroideryCommand.Jump),
            (20, 0, EmbroideryCommand.Jump), (30, 0, EmbroideryCommand.Jump)]);
        var (data, count) = InterpolateTrims(input, 4, 3, null, false);
        Assert.Equal(5, count);
        Assert.Equal(EmbroideryCommand.Trim, Commands(data, count)[1]);
        Assert.Equal(0, data[StitchStride]);
        Assert.Equal(EmbroideryCommand.Jump, Commands(data, count)[4]);
    }

    [Fact]
    public void InterpolateTrims_Distance_Trim_On_First_Jump_Keeps_Finite_Coordinates()
    {
        var input = Build([(0, 0, EmbroideryCommand.Stitch), (500, 0, EmbroideryCommand.Jump)]);
        var (data, count) = InterpolateTrims(input, 2, null, 30, false);
        Assert.Equal(3, count);
        Assert.Equal(EmbroideryCommand.Trim, Commands(data, count)[1]);
        Assert.True(double.IsFinite(data[StitchStride]) && double.IsFinite(data[StitchStride + 1]));
        Assert.Equal(0, data[StitchStride]);
    }

    [Fact]
    public void InterpolateTrims_Clipping_Keeps_Travel_Jumps_After_A_Trim()
    {
        var input = Build([(0, 0, EmbroideryCommand.Stitch), (10, 0, EmbroideryCommand.Jump),
            (20, 0, EmbroideryCommand.Jump), (30, 0, EmbroideryCommand.Jump),
            (30, 0, EmbroideryCommand.Stitch)]);
        var (data, count) = InterpolateTrims(input, 5, 3, null, true);
        Assert.Equal(6, count);
        var cmds = Commands(data, count);
        Assert.Equal(EmbroideryCommand.Trim, cmds[1]);
        Assert.Equal(EmbroideryCommand.Jump, cmds[4]);
        Assert.Equal(EmbroideryCommand.Stitch, cmds[5]);
    }

    [Fact]
    public void InterpolateTrims_Clipping_A_Zero_Jump_Keeps_The_Run_For_Trim_Detection()
    {
        var input = Build([(0, 0, EmbroideryCommand.Stitch), (0, 0, EmbroideryCommand.Jump),
            (10, 0, EmbroideryCommand.Jump), (20, 0, EmbroideryCommand.Jump),
            (20, 0, EmbroideryCommand.Stitch)]);
        var (data, count) = InterpolateTrims(input, 5, 3, null, true);
        Assert.Equal(EmbroideryCommand.Trim, Commands(data, count)[1]);
    }

    [Fact]
    public void InterpolateTrims_A_Long_Jump_Run_Trims_Once()
    {
        var triples = new List<(int, int, EmbroideryCommand)> { (0, 0, EmbroideryCommand.Stitch) };
        for (var i = 1; i <= 6; i++)
            triples.Add((i * 20, 0, EmbroideryCommand.Jump));
        var input = Build([.. triples]);
        var (data, count) = InterpolateTrims(input, triples.Count, null, 30, false);
        Assert.Equal(1, Commands(data, count).Count(c => c == EmbroideryCommand.Trim));
    }

    [Fact]
    public void CoalesceSplitLongStitches_Merges_Even_Splits_And_Preserves_Travel_Jumps()
    {
        var input = Build([
            (-100, 0, EmbroideryCommand.Jump), (-200, 0, EmbroideryCommand.Jump),
            (-200, 0, EmbroideryCommand.Stitch), (-234, 101, EmbroideryCommand.Jump),
            (-269, 203, EmbroideryCommand.Jump), (-303, 304, EmbroideryCommand.Jump),
            (-337, 405, EmbroideryCommand.Stitch), (-237, 408, EmbroideryCommand.Jump),
            (-137, 412, EmbroideryCommand.Jump), (-37, 415, EmbroideryCommand.Stitch),
            (73, 435, EmbroideryCommand.Jump), (93, 439, EmbroideryCommand.Stitch),
            (214, 489, EmbroideryCommand.Jump), (224, 489, EmbroideryCommand.Stitch),
            (304, 529, EmbroideryCommand.Jump), (384, 569, EmbroideryCommand.Jump),
            (399, 576, EmbroideryCommand.Stitch), (459, 576, EmbroideryCommand.Jump),
            (519, 576, EmbroideryCommand.Jump), (579, 576, EmbroideryCommand.Stitch),
            (581, 578, EmbroideryCommand.Jump), (577, 574, EmbroideryCommand.Jump),
            (579, 576, EmbroideryCommand.Jump), (800, 576, EmbroideryCommand.Jump),
            (800, 576, EmbroideryCommand.Stitch), (800, 576, EmbroideryCommand.End),
        ]);
        var (data, count) = CoalesceSplitLongStitches(input, 26, 121);
        Assert.Equal([
            EmbroideryCommand.Jump, EmbroideryCommand.Jump, EmbroideryCommand.Stitch,
            EmbroideryCommand.Stitch, EmbroideryCommand.Stitch, EmbroideryCommand.Jump,
            EmbroideryCommand.Stitch, EmbroideryCommand.Jump, EmbroideryCommand.Stitch,
            EmbroideryCommand.Jump, EmbroideryCommand.Jump, EmbroideryCommand.Stitch,
            EmbroideryCommand.Jump, EmbroideryCommand.Jump, EmbroideryCommand.Stitch,
            EmbroideryCommand.Jump, EmbroideryCommand.Jump, EmbroideryCommand.Jump,
            EmbroideryCommand.Jump, EmbroideryCommand.Stitch, EmbroideryCommand.End,
        ], Commands(data, count));
        Assert.Equal(-337, data[3 * StitchStride]);
        Assert.Equal(405, data[3 * StitchStride + 1]);
        Assert.Equal(-37, data[4 * StitchStride]);
        Assert.Equal(415, data[4 * StitchStride + 1]);
    }
}
