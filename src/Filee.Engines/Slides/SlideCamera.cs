// DrawingML's cameras (ECMA-376 Part 1, 20.1.5.5 and 20.1.10.47) and the slide model's turns.
//
// A camera's rotation is a longitude about the vertical axis, then a latitude about the horizontal one, then a
// revolution about the view, counter-clockwise: a latitude above 0 brings the top nearer, a longitude above 0 turns the
// left side away. The model (and OpenDocument's extrusions) turns about z first, then y, then x, so the angles are
// worked over through the rotation matrix, not copied.
//
// The standard only names the presets. The angles here are the ones that make the isometric and off-axis presets agree
// with each other (three sides of one cube), the rest the angles PowerPoint is known to use for them or, for the heroic
// and "above" ones, close to it; none was measured against PowerPoint.

namespace Filee.Engines.Slides;

internal static class SlideCamera
{
    /// <summary>The camera's opening angle in perspective, in degrees, when the file gives none.</summary>
    public const float DefaultFieldOfView = 45;

    /// <summary>How a camera sees a shape: its rotation in DrawingML's degrees, and its projection.</summary>
    /// <param name="Skew">An oblique view: how far the depth shows, along <paramref name="SkewAngle"/> (counter-clockwise from the right).</param>
    internal readonly record struct View(float Latitude = 0, float Longitude = 0, float Revolution = 0, bool Perspective = false, float FieldOfView = 0,
        float Skew = 0, float SkewAngle = 0);

    /// <summary>The view of a camera preset (ST_PresetCameraType); straight on for one that isn't known.</summary>
    public static View Preset(string? name)
    {
        static View Parallel(float latitude, float longitude, float revolution) => new(latitude, longitude, revolution);
        static View Perspective(float latitude, float longitude, float revolution = 0, float field = DefaultFieldOfView) => new(latitude, longitude, revolution, true, field);
        switch (name)
        {
            case "isometricLeftDown": return Parallel(35, 45, 0);
            case "isometricLeftUp": return Parallel(325, 45, 0);
            case "isometricRightUp": return Parallel(35, 315, 0);
            case "isometricRightDown": return Parallel(325, 315, 0);
            case "isometricTopUp": return Parallel(324.6f, 314.7f, 60.2f);
            case "isometricTopDown": return Parallel(324.6f, 45.3f, 299.8f);
            case "isometricBottomUp": return Parallel(35.4f, 45.3f, 60.2f);
            case "isometricBottomDown": return Parallel(35.4f, 314.7f, 299.8f);
            case "isometricOffAxis1Left": return Parallel(18, 64, 0);
            case "isometricOffAxis1Right": return Parallel(18, 334, 0);
            case "isometricOffAxis1Top": return Parallel(301.3f, 306.5f, 57.6f);
            case "isometricOffAxis2Left": return Parallel(18, 26, 0);
            case "isometricOffAxis2Right": return Parallel(18, 296, 0);
            case "isometricOffAxis2Top": return Parallel(301.3f, 53.5f, 302.4f);
            case "isometricOffAxis3Left": return Parallel(342, 64, 0);
            case "isometricOffAxis3Right": return Parallel(342, 334, 0);
            case "isometricOffAxis3Bottom": return Parallel(58.7f, 306.5f, 302.4f);
            case "isometricOffAxis4Left": return Parallel(342, 26, 0);
            case "isometricOffAxis4Right": return Parallel(342, 296, 0);
            case "isometricOffAxis4Bottom": return Parallel(58.7f, 53.5f, 57.6f);
            case "perspectiveFront" or "legacyPerspectiveFront": return Perspective(0, 0);
            case "perspectiveLeft": return Perspective(0, 20);
            case "perspectiveRight": return Perspective(0, 340);
            case "perspectiveAbove": return Perspective(340, 0);
            case "perspectiveBelow": return Perspective(20, 0);
            case "perspectiveAboveLeftFacing": return Perspective(10, 40);
            case "perspectiveAboveRightFacing": return Perspective(10, 320);
            case "perspectiveContrastingLeftFacing": return Perspective(10.4f, 43.9f, 356.4f);
            case "perspectiveContrastingRightFacing": return Perspective(10.4f, 316.1f, 3.6f);
            case "perspectiveHeroicLeftFacing": return Perspective(8, 34, 357);
            case "perspectiveHeroicRightFacing": return Perspective(8, 326, 3);
            case "perspectiveHeroicExtremeLeftFacing": return Perspective(8.1f, 34.5f, 357.1f, 80);
            case "perspectiveHeroicExtremeRightFacing": return Perspective(8.1f, 325.5f, 2.9f, 80);
            case "perspectiveRelaxed": return Perspective(309.6f, 0);
            case "perspectiveRelaxedModerately": return Perspective(324.8f, 0);
        }
        // Oblique views, and the older perspective ones with their vanishing point to one side: the face stays as it is
        // and the depth shows towards the named side.
        if (name is null || name.EndsWith("Front", StringComparison.Ordinal)
            || !name.StartsWith("oblique", StringComparison.Ordinal) && !name.StartsWith("legacyOblique", StringComparison.Ordinal) && !name.StartsWith("legacyPerspective", StringComparison.Ordinal))
            return default;
        bool Has(string part) => name.Contains(part, StringComparison.Ordinal);
        var angle = (Has("Top"), Has("Bottom"), Has("Left"), Has("Right")) switch
        {
            (true, _, true, _) => 135f,
            (true, _, _, true) => 45,
            (true, _, _, _) => 90,
            (_, true, true, _) => -135,
            (_, true, _, true) => -45,
            (_, true, _, _) => -90,
            (_, _, true, _) => 180,
            _ => 0,
        };
        return new View(Skew: 0.5f, SkewAngle: angle);
    }

    /// <summary>The model's turn (degrees about x, y and z; see <see cref="SlideThreeD"/>) for a camera's rotation.</summary>
    public static (float X, float Y, float Z) Turn(float latitude, float longitude, float revolution)
    {
        var (sa, ca) = MathF.SinCos(Radians(-latitude));
        var (sb, cb) = MathF.SinCos(Radians(-longitude));
        var (sc, cc) = MathF.SinCos(Radians(-revolution));
        // Rz(c) · Rx(a) · Ry(b).
        return Apart(cc * cb - sc * sa * sb, -sc * ca, cc * sb + sc * sa * cb, sc * cb + cc * sa * sb, cc * ca, sc * sb - cc * sa * cb, ca * cb);
    }

    /// <summary>The model's turn that is the turn <paramref name="x"/>, <paramref name="y"/>, <paramref name="z"/> and then one of <paramref name="about"/> degrees clockwise on the page.</summary>
    public static (float X, float Y, float Z) Then(float about, float x, float y, float z)
    {
        if (about == 0 || x == 0 && y == 0)
            return (x, y, z + about);
        var (sa, ca) = MathF.SinCos(Radians(x));
        var (sb, cb) = MathF.SinCos(Radians(y));
        var (sc, cc) = MathF.SinCos(Radians(z));
        var (st, ct) = MathF.SinCos(Radians(about));
        // Rx(a) · Ry(b) · Rz(c), its first two rows turned.
        var (m00, m01, m02) = (cb * cc, -cb * sc, sb);
        var (m10, m11, m12) = (ca * sc + sa * sb * cc, ca * cc - sa * sb * sc, -sa * cb);
        return Apart(ct * m00 - st * m10, ct * m01 - st * m11, ct * m02 - st * m12, st * m00 + ct * m10, st * m01 + ct * m11, st * m02 + ct * m12, ca * cb);
    }

    /// <summary>A rotation matrix taken apart as Rx · Ry · Rz.</summary>
    private static (float X, float Y, float Z) Apart(float m00, float m01, float m02, float m10, float m11, float m12, float m22)
    {
        var y = MathF.Asin(Math.Clamp(m02, -1, 1));
        return MathF.Abs(m02) < 0.99999f
            ? (Degrees(MathF.Atan2(-m12, m22)), Degrees(y), Degrees(MathF.Atan2(-m01, m00)))
            : (0, Degrees(y), Degrees(MathF.Atan2(m10, m11)));
    }

    /// <summary>A camera's rotation (degrees, 0 up to 360) for the model's turn.</summary>
    public static (float Latitude, float Longitude, float Revolution) Rotation(float x, float y, float z)
    {
        var (sa, ca) = MathF.SinCos(Radians(x));
        var (sb, cb) = MathF.SinCos(Radians(y));
        var (sc, cc) = MathF.SinCos(Radians(z));
        // Rx(a) · Ry(b) · Rz(c), taken apart as Rz · Rx · Ry.
        var (m00, m01) = (cb * cc, -cb * sc);
        var (m10, m11) = (ca * sc + sa * sb * cc, ca * cc - sa * sb * sc);
        var (m20, m21, m22) = (sa * sc - ca * sb * cc, sa * cc + ca * sb * sc, ca * cb);
        var latitude = MathF.Asin(Math.Clamp(m21, -1, 1));
        var (longitude, revolution) = MathF.Abs(m21) < 0.99999f
            ? (MathF.Atan2(-m20, m22), MathF.Atan2(-m01, m11))
            : (0, MathF.Atan2(m10, m00));
        static float Positive(float radians)
        {
            var degrees = Degrees(-radians);
            return degrees < 0 ? degrees + 360 : degrees;
        }
        return (Positive(latitude), Positive(longitude), Positive(revolution));
    }

    private static float Radians(float degrees) => float.IsFinite(degrees) ? degrees % 360 * MathF.PI / 180 : 0;

    /// <summary>Degrees to a hundredth, so an unturned shape stays one.</summary>
    private static float Degrees(float radians) => MathF.Round(radians * 180 / MathF.PI, 2) + 0f;
}
