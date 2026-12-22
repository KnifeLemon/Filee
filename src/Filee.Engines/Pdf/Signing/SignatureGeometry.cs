// Points, sizes and rectangles for signatures, with the origin at the top left and Y growing downwards.

namespace Filee.Engines.Pdf.Signing;

/// <summary>A point with the origin at the top left and Y growing downwards.</summary>
public readonly record struct PointD(double X, double Y);

/// <summary>A size, in PDF points unless stated otherwise.</summary>
public readonly record struct SizeD(double Width, double Height);

/// <summary>A rectangle with the origin at the top left and Y growing downwards.</summary>
public readonly record struct RectD(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public PointD Center => new(X + Width / 2, Y + Height / 2);
}
