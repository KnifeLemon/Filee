// The arithmetic of a tilted crop frame: turning, keeping it on the picture, resizing it and the corners it saves.

using Avalonia;
using Filee.App.Controls;

namespace Filee.App.Tests;

public class CropRotationTests
{
    private static readonly Size Picture = new(1600, 1000);

    [Fact]
    public void Angles_stay_between_minus_180_and_180()
    {
        Assert.Equal(-170, CropRotation.Normalize(190));
        Assert.Equal(180, CropRotation.Normalize(-180));
        Assert.Equal(10, CropRotation.Normalize(370));
    }

    [Fact]
    public void A_frame_that_fits_keeps_its_place_and_one_that_does_not_shrinks_in_shape()
    {
        var small = new Rect(600, 400, 200, 100);
        Assert.Equal(small, CropRotation.Fit(small, 30, Picture));

        var whole = CropRotation.Fit(new Rect(Picture), 30, Picture);
        Assert.True(CropRotation.Fits(whole, 30, Picture));
        Assert.Equal(1.6, whole.Width / whole.Height, 6);
        Assert.True(whole.Width < 1600);
    }

    [Fact]
    public void Resizing_a_tilted_frame_holds_the_opposite_corner_still()
    {
        var start = new Rect(600, 400, 300, 200);
        var held = CropRotation.Corners(start, 25)[0];
        var resized = CropRotation.Resize(start, new Rect(600, 400, 400, 250), 25, Picture);
        var now = CropRotation.Corners(resized, 25)[0];
        Assert.Equal(held.X, now.X, 6);
        Assert.Equal(held.Y, now.Y, 6);

        var huge = CropRotation.Resize(start, new Rect(600, 400, 5000, 4000), 25, Picture);
        Assert.True(CropRotation.Fits(huge, 25, Picture));
    }

    [Fact]
    public void Dragging_round_the_centre_turns_by_whole_degrees_or_steps()
    {
        var centre = new Point(100, 100);
        var from = new Point(200, 100);
        var to = CropRotation.Turn(from, centre, 20.3);
        Assert.Equal(20, CropRotation.Dragged(0, centre, from, to, steps: false));
        Assert.Equal(15, CropRotation.Dragged(0, centre, from, to, steps: true));
    }

    [Fact]
    public void The_saved_corners_have_the_size_of_the_frame()
    {
        var quad = CropRotation.Quad(new Rect(0.25, 0.25, 0.5, 0.5), 20, 1600, 1000);
        Assert.True(CropMath.IsValidQuad(quad, 1600, 1000));
        Assert.Equal(new PixelSize(800, 500), CropMath.PerspectiveSize(quad, 1600, 1000));
    }
}
