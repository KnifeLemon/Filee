// Filee's slide model: what a picture of each slide of a deck needs, resolved by the reader so the renderer draws
// without knowing the file format. PPTX fills it today (PptxSlideReader); the PPT, ODP / ODG and Visio readers are meant
// to fill the same model:
//
// - Geometry is resolved to outlines (SlidePath) in the element's own box, so every format's way of describing shapes
//   ends in the same place: DrawingML preset and custom geometry (ShapeGeometry), ODF draw:enhanced-geometry (the same
//   kind of formula and path language), Visio Geometry sections (MoveTo / LineTo / ArcTo / NURBS rows in shape units),
//   PPT's escher shape types (the same presets by number, its vertices as custom geometry).
// - Text is the document model's paragraphs (HParagraph with HText / HTab / HLink / HLineBreak), which the ODT and DOCX
//   readers already make, laid out by the layout engine. Bullets and numbers are resolved into the paragraph's text, so
//   a reader decides them once (PowerPoint's auto numbers, ODF list styles, Visio bullets).
// - Placeholders, masters, layouts and themes are inherited by the reader: an element holds its final fill, line and
//   text. Masters in ODP (style:master-page) and Visio (master shapes) resolve the same way.
// - Fills, lines and colours are final values (SKColor with alpha), pictures their encoded bytes.
//
// A deck read to be written as another deck (a reader's editable mode) also says what a picture doesn't need: hidden
// slides, speaker notes, names, descriptions and links; and for PptxDeckWriter (OdfDrawReader, the whiteboards) the master
// a slide is on with its placeholders' text levels, which placeholder a shape is and the shapes a connector joins. The
// Elements of a slide with a master are only its own; its master's shapes are in the master. The renderer takes decks read
// for drawing, the ODP writer decks whose slides have no master (PptxSlideReader's).
//
// Lengths are points, y downwards, each element's box in its parent's coordinates (the slide, or a group's child space).

using Filee.Engines.Hwp.Hwpx;
using SkiaSharp;

namespace Filee.Engines.Slides;

/// <summary>A deck: slides of one size.</summary>
internal sealed class SlideDeck
{
    public required float Width { get; init; }
    public required float Height { get; init; }
    public string? Title { get; init; }
    public List<Slide> Slides { get; } = [];

    /// <summary>What the reader left out (videos, pictures it can't decode) or drew another way, for the file's result.</summary>
    public List<Core.Conversion.LeftOutPart> LeftOut { get; } = [];
}

/// <summary>One slide as it is shown: background, then the elements in drawing order (master and layout ones first).</summary>
internal sealed class Slide
{
    /// <summary>The fill behind everything; null = white.</summary>
    public SlideFill? Background { get; set; }

    /// <summary>Effects of the background, which is drawn as a shape as large as the slide.</summary>
    public SlideEffects? BackgroundEffects { get; set; }

    public List<SlideElement> Elements { get; } = [];

    /// <summary>The slide's own name; null for none (editable decks only, as the members below).</summary>
    public string? Name { get; set; }

    /// <summary>Left out of the slide show.</summary>
    public bool Hidden { get; set; }

    /// <summary>The speaker notes, a paragraph per line.</summary>
    public IReadOnlyList<string> Notes { get; set; } = [];

    /// <summary>
    /// The master the slide is on, whose shapes are then not among <see cref="Elements"/>; a slide that shows the
    /// master's background has the very same <see cref="Background"/> as it. Null in a deck read for drawing.
    /// </summary>
    public SlideMaster? Master { get; set; }

    /// <summary>The master's shapes show behind the slide's.</summary>
    public bool ShowsMaster { get; set; } = true;
}

/// <summary>A master of an editable deck: its background, its own shapes and its placeholders.</summary>
internal sealed class SlideMaster
{
    public string? Name { get; init; }
    public SlideFill? Background { get; init; }
    public List<SlideElement> Elements { get; } = [];
    public List<SlidePlaceholder> Placeholders { get; } = [];

    public SlidePlaceholder? Placeholder(PlaceholderKind kind) => Placeholders.FirstOrDefault(p => p.Kind == kind);
}

/// <summary>What a placeholder holds.</summary>
internal enum PlaceholderKind
{
    Title,
    Subtitle,

    /// <summary>The outline: text on up to nine levels.</summary>
    Body,
    DateTime,
    Footer,
    SlideNumber,
}

/// <summary>A master's placeholder: where it is, its text frame's settings (no paragraphs) and how each level's text looks.</summary>
/// <param name="Bounds">Its box; null when the master only has its styles.</param>
internal sealed record SlidePlaceholder(PlaceholderKind Kind, SKRect? Bounds, SlideTextFrame Frame, IReadOnlyList<SlideTextLevel> Levels);

/// <summary>How the text of one outline level looks: a paragraph without text, its bullet or number and a tab when it has one.</summary>
internal sealed record SlideTextLevel(HParagraph Paragraph);

/// <summary>Something drawn on a slide, in a box of its parent, turned and mirrored about the box's centre.</summary>
internal abstract class SlideElement
{
    /// <summary>The box in the parent's coordinates (points), before rotation.</summary>
    public SKRect Bounds { get; set; }

    /// <summary>Degrees clockwise about the centre of <see cref="Bounds"/>.</summary>
    public float Rotation { get; set; }

    public bool FlipHorizontal { get; set; }
    public bool FlipVertical { get; set; }

    /// <summary>The element's name and the text that describes it (editable decks only, as <see cref="Link"/>).</summary>
    public string? Name { get; set; }

    public string? Description { get; set; }

    /// <summary>Where a click on the element leads: an address, or "#" and a slide's name.</summary>
    public string? Link { get; set; }
}

/// <summary>A shape: outlines with a fill and a line, and text. A picture is a shape filled with a picture.</summary>
internal sealed class SlideShape : SlideElement
{
    /// <summary>Outlines in the box's own coordinates (0, 0)–(width, height).</summary>
    public IReadOnlyList<SlidePath> Paths { get; set; } = [];

    public SlideFill? Fill { get; set; }
    public SlideLine? Line { get; set; }
    public SlideTextFrame? Text { get; set; }

    /// <summary>A picture fill keeps its place in the box when the shape turns (DrawingML rotWithShape) — always, for pictures.</summary>
    public bool IsPicture { get; set; }

    /// <summary>A highlighter's stroke: its one colour is multiplied with what is under it (decks that are drawn only).</summary>
    public bool IsMarker { get; set; }

    /// <summary>
    /// A chart: the renderer draws it; what takes pictures (the ODP writer, the deck's text) takes the picture of it the
    /// shape's fill makes when asked.
    /// </summary>
    public Charts.Chart? Chart { get; set; }

    /// <summary>Shadows, glow, soft edges, reflection and other effects of the shape; null for none.</summary>
    public SlideEffects? Effects { get; set; }

    /// <summary>The shape as a solid: turned in space, extruded, its edges bevelled; null for a flat one.</summary>
    public SlideThreeD? ThreeD { get; set; }

    /// <summary>
    /// The DrawingML preset the outlines may be, as the reader knows it from the file; a hint, since a file's own path
    /// under a preset's name can be another one: a writer compares the outlines (PresetMatch).
    /// </summary>
    public SlidePreset? Preset { get; set; }

    /// <summary>The placeholder the shape is on its slide; null for none (editable decks only).</summary>
    public PlaceholderKind? Placeholder { get; set; }

    /// <summary>A connector's ends: the shapes it joins (editable decks only); null for any other shape.</summary>
    public SlideConnection? Connection { get; set; }

    /// <summary>Another shape with the same members.</summary>
    public SlideShape Copy() => (SlideShape)MemberwiseClone();
}

/// <summary>A preset shape by its DrawingML name (<see cref="PresetShapes"/>) with the adjust values that aren't its defaults.</summary>
internal sealed record SlidePreset(string Name, IReadOnlyDictionary<string, double>? Adjust = null);

/// <summary>The shapes a connector starts and ends at; null for a loose end.</summary>
internal sealed record SlideConnection(SlideShape? Start, SlideShape? End);

/// <summary>
/// The effects of a shape, or of a run of text (DrawingML a:effectLst; ODF draw:shadow and LibreOffice's loext:glow-*
/// and loext:softedge-*). A shape's are drawn about its outlines (fill and line), about its text too where it has no
/// fill, and its reflection shows its text always.
/// </summary>
internal sealed record SlideEffects
{
    public SlideShadow? Shadow { get; init; }
    public SlideGlow? Glow { get; init; }

    /// <summary>How far in from the outline the shape fades out, in points; 0 = a hard edge.</summary>
    public float SoftEdge { get; init; }

    public SlideReflection? Reflection { get; init; }

    /// <summary>A second shadow behind the first one (double preset shadows, an outer and a preset shadow together).</summary>
    public SlideShadow? SecondShadow { get; init; }

    /// <summary>
    /// A shadow inside the shape, as if its surface lay deeper than what is around it: its offset points to where the
    /// shape's own outline throws it. Its scale and skew count for nothing.
    /// </summary>
    public SlideShadow? InnerShadow { get; init; }

    /// <summary>The whole shape blurred.</summary>
    public SlideBlur? Blur { get; init; }

    /// <summary>A second fill blended over the shape.</summary>
    public SlideFillOverlay? Overlay { get; init; }

    public bool IsNone => !HasUnder && !(SoftEdge > 0) && InnerShadow is null && Blur is null && Overlay is null;

    /// <summary>Something is drawn behind the shape: a shadow, a glow or a reflection.</summary>
    public bool HasUnder => Shadow is not null || SecondShadow is not null || Glow is not null || Reflection is not null;

    /// <summary>These effects without what is drawn behind the shape.</summary>
    public SlideEffects WithoutUnder() => this with { Shadow = null, SecondShadow = null, Glow = null, Reflection = null };
}

/// <summary>A shadow behind the shape, moved by an offset on the page.</summary>
/// <param name="Blur">The blur radius in points.</param>
/// <param name="OffsetX">Points to the right.</param>
/// <param name="OffsetY">Points down.</param>
internal sealed record SlideShadow(SKColor Color, float Blur, float OffsetX, float OffsetY)
{
    /// <summary>The shadow's size as a share of the shape's; negative mirrors it (a shadow that falls forward).</summary>
    public float ScaleX { get; init; } = 1;

    public float ScaleY { get; init; } = 1;

    /// <summary>Degrees the shadow leans across (DrawingML kx) and down (ky): x grows by tan(kx) per point of y.</summary>
    public float SkewX { get; init; }

    public float SkewY { get; init; }

    /// <summary>The point of the shape's box that scaling and leaning keep, as fractions of it (0, 0 = its top left corner).</summary>
    public SKPoint Align { get; init; } = new(0.5f, 1);

    /// <summary>The offset, scale and lean are along the shape's own axes, turned with it, instead of the page's.</summary>
    public bool TurnsWithShape { get; init; }

    /// <summary>The shape's own outline moved, neither scaled nor leaning.</summary>
    public bool IsPlain => ScaleX == 1 && ScaleY == 1 && SkewX == 0 && SkewY == 0;
}

/// <summary>A blur of <paramref name="Radius"/> points of the whole shape.</summary>
/// <param name="Grows">The blurred edge reaches out past the shape's bounds; else it is cut off there.</param>
internal sealed record SlideBlur(float Radius, bool Grows);

/// <summary>A fill blended over a shape's own (DrawingML a:fillOverlay).</summary>
internal sealed record SlideFillOverlay(SlideFill Fill, SKBlendMode Blend);

/// <summary>A soft coloured halo <paramref name="Radius"/> points wide around the shape.</summary>
internal sealed record SlideGlow(SKColor Color, float Radius);

/// <summary>A mirror image of the shape under it, fading from <paramref name="StartAlpha"/> to <paramref name="EndAlpha"/>.</summary>
/// <param name="EndPosition">Where the fade ends, as a fraction of the shape's height (0–1).</param>
/// <param name="Distance">The gap between the shape and its reflection, in points.</param>
/// <param name="Blur">The reflection's blur radius in points.</param>
internal sealed record SlideReflection(float StartAlpha, float EndAlpha, float EndPosition, float Distance, float Blur)
{
    /// <summary>Where the fade starts, as a fraction of the shape's height (0–1).</summary>
    public float StartPosition { get; init; }

    /// <summary>The way the reflection lies from the shape, in degrees clockwise from the right (90 = below).</summary>
    public float Direction { get; init; } = 90;

    /// <summary>The way it fades, in degrees clockwise from the right (90 = downwards).</summary>
    public float FadeDirection { get; init; } = 90;

    /// <summary>The reflection's size as a share of the shape's; negative mirrors it.</summary>
    public float ScaleX { get; init; } = 1;

    public float ScaleY { get; init; } = -1;

    /// <summary>Degrees the reflection leans, as a shadow's (<see cref="SlideShadow.SkewX"/>).</summary>
    public float SkewX { get; init; }

    public float SkewY { get; init; }

    /// <summary>The point of the shape's box that mirroring keeps, as fractions of it.</summary>
    public SKPoint Align { get; init; } = new(0.5f, 1);

    /// <summary>The reflection turns with the shape; else it lies under the turned shape on the page.</summary>
    public bool TurnsWithShape { get; init; } = true;

    /// <summary>The plain mirror image under the shape's box that ODP can hold as a copy of the shape.</summary>
    public bool IsPlain => ScaleX == 1 && ScaleY == -1 && SkewX == 0 && SkewY == 0 && Align.Y == 1 && Direction == 90 && FadeDirection == 90 && StartPosition == 0;
}

/// <summary>
/// A shape seen in space: its front face turned about the box's centre (degrees: about the x axis, tilting the top
/// away; about the y axis, turning the right side away; about the z axis, clockwise), extruded backwards
/// <see cref="Depth"/> points in <see cref="Color"/> (null: the fill, shaded).
/// </summary>
/// <param name="Perspective">Seen in perspective, else in parallel projection.</param>
/// <param name="SkewAmount">
/// An oblique view of a parallel projection (ODF draw:extrusion-skew): the depth shown as this fraction of it, along
/// <see cref="SkewAngle"/> (degrees counter-clockwise from the right). 0 for none.
/// </param>
internal sealed record SlideThreeD(float RotationX, float RotationY, float RotationZ, float Depth, SKColor? Color = null, bool Perspective = false,
    float SkewAmount = 0, float SkewAngle = 0)
{
    /// <summary>The front edge cut to a profile; null for a sharp one.</summary>
    public SlideBevel? BevelTop { get; init; }

    /// <summary>The back edge's profile (kept for writers; it is not drawn).</summary>
    public SlideBevel? BevelBottom { get; init; }

    /// <summary>What the surface looks like, as DrawingML names it (ST_PresetMaterialType); null = warmMatte, the default.</summary>
    public string? Material { get; init; }

    /// <summary>What lights it; null for ODF's and older extrusions, lit from the upper left, their front face as it is.</summary>
    public SlideLight? Light { get; init; }

    /// <summary>The width of an edge line round the whole solid, in points; 0 for none.</summary>
    public float ContourWidth { get; init; }

    public SKColor? ContourColor { get; init; }

    /// <summary>How far the front lies before the slide's plane, in points.</summary>
    public float Elevation { get; init; }

    /// <summary>The camera's opening angle in perspective, in degrees; 0 = the viewer three sizes of the shape away.</summary>
    public float FieldOfView { get; init; }

    /// <summary>Neither turned nor extruded; it may still have a bevelled edge or a contour (<see cref="HasSurface"/>).</summary>
    public bool IsFlat => !(Depth > 0) && RotationX == 0 && RotationY == 0 && RotationZ == 0;

    public bool HasSurface => BevelTop is not null || ContourWidth > 0;
}

/// <summary>An edge cut <paramref name="Width"/> points in and <paramref name="Height"/> points deep, to a profile DrawingML names (ST_BevelPresetType).</summary>
internal sealed record SlideBevel(float Width, float Height, string Preset = "circle");

/// <summary>A light rig as DrawingML names it (ST_LightRigType), and the side it stands on (ST_LightRigDirection).</summary>
/// <param name="Turn">Degrees clockwise the rig is turned about the view, on top of its direction.</param>
internal sealed record SlideLight(string Rig, string Direction = "t", float Turn = 0);

/// <summary>How a path's inside is filled.</summary>
internal enum PathFill
{
    None,
    Normal,

    /// <summary>The fill lightened (3D-looking parts of presets such as can and cube).</summary>
    Lighten,
    LightenLess,
    Darken,
    DarkenLess,
}

/// <summary>One outline of a shape; open paths are only stroked.</summary>
internal sealed record SlidePath(SKPath Path, PathFill Fill = PathFill.Normal, bool Stroke = true);

/// <summary>Elements drawn in a child space mapped onto <see cref="SlideElement.Bounds"/>.</summary>
internal sealed class SlideGroup : SlideElement
{
    /// <summary>The child space that maps onto the group's box.</summary>
    public SKRect ChildBounds { get; set; }

    public List<SlideElement> Children { get; } = [];

    /// <summary>Effects of everything in the group together; null for none.</summary>
    public SlideEffects? Effects { get; set; }

    /// <summary>The ODF 3D scene the children are a picture of, for the ODF writer; null for any other group.</summary>
    public SlideSceneNode? Scene { get; set; }
}

/// <summary>An element of an ODF 3D scene (dr3d:scene, light, cube, sphere, extrude, rotate), its values checked to be plain.</summary>
/// <param name="Attributes">Its attributes, by their names with the prefixes dr3d and svg.</param>
/// <param name="Properties">The dr3d graphic properties of its style, the same way.</param>
internal sealed record SlideSceneNode(string Name, IReadOnlyList<(string Name, string Value)> Attributes, IReadOnlyList<(string Name, string Value)> Properties,
    SlideFill? Fill = null, SlideLine? Line = null)
{
    public List<SlideSceneNode> Children { get; } = [];
}

/// <summary>A table: columns, rows of cells; cells covered by a merged cell are marked.</summary>
internal sealed class SlideTable : SlideElement
{
    public float[] Columns { get; set; } = [];
    public List<SlideTableRow> Rows { get; } = [];

    /// <summary>The fill behind all cells; null for none.</summary>
    public SlideFill? Fill { get; set; }

    /// <summary>Effects of the table as a whole.</summary>
    public SlideEffects? Effects { get; set; }
}

internal sealed class SlideTableRow
{
    /// <summary>The height the row asks for; content taller than that makes it taller.</summary>
    public float Height { get; set; }

    public List<SlideTableCell> Cells { get; } = [];
}

internal sealed class SlideTableCell
{
    public int ColumnSpan { get; set; } = 1;
    public int RowSpan { get; set; } = 1;

    /// <summary>Covered by a cell spanning over it: not drawn.</summary>
    public bool Covered { get; set; }

    public SlideFill? Fill { get; set; }

    /// <summary>The bevelled edge of a filled cell, with its light and material (always flat); null for none.</summary>
    public SlideThreeD? ThreeD { get; set; }

    public SlideLine? Left { get; set; }
    public SlideLine? Right { get; set; }
    public SlideLine? Top { get; set; }
    public SlideLine? Bottom { get; set; }

    /// <summary>Lines from the top-left to the bottom-right corner and from the bottom-left to the top-right.</summary>
    public SlideLine? DiagonalDown { get; set; }
    public SlideLine? DiagonalUp { get; set; }

    public SlideTextFrame Text { get; set; } = new();
}

/// <summary>Where the text of a frame sits vertically.</summary>
internal enum TextAnchor
{
    Top,
    Middle,
    Bottom,
}

/// <summary>Which way a frame's lines run.</summary>
internal enum TextDirection
{
    Horizontal,

    /// <summary>Turned 90° clockwise: lines run down, the next one to the left (DrawingML vert).</summary>
    Down,

    /// <summary>Turned 270°: lines run up, the next one to the right (DrawingML vert270).</summary>
    Up,
}

/// <summary>The text of a shape or a table cell.</summary>
internal sealed class SlideTextFrame
{
    public List<HParagraph> Paragraphs { get; } = [];

    /// <summary>The outline level of each paragraph (0 = the top one), when the reader knows them; else empty.</summary>
    public List<int> Levels { get; } = [];

    /// <summary>The geometry's text rectangle in the box's coordinates; null = the whole box.</summary>
    public SKRect? Area { get; set; }

    public float InsetLeft { get; set; } = 7.2f;
    public float InsetTop { get; set; } = 3.6f;
    public float InsetRight { get; set; } = 7.2f;
    public float InsetBottom { get; set; } = 3.6f;

    public TextAnchor Anchor { get; set; }

    /// <summary>The text block is centred across the frame (DrawingML anchorCtr).</summary>
    public bool AnchorCenter { get; set; }

    /// <summary>Lines wrap at the frame's width; off, each paragraph is one line however long.</summary>
    public bool Wrap { get; set; } = true;

    public TextDirection Direction { get; set; }

    /// <summary>
    /// Which glyphs of vertical text stand upright: the CJK ones in East Asian vertical text (eaVert, mongolianVert),
    /// every one in stacked text (wordArtVert); the rest lie turned with <see cref="Direction"/>.
    /// </summary>
    public Typesetting.UprightGlyphs Upright { get; set; }

    public int Columns { get; set; } = 1;
    public float ColumnGap { get; set; }

    /// <summary>Extra degrees the text turns about the frame's centre (DrawingML bodyPr rot).</summary>
    public float Rotation { get; set; }

    /// <summary>
    /// The shape the text is bent into (DrawingML a:prstTxWarp, its name one of <see cref="TextWarps"/>) with its adjust
    /// values; null for text that isn't bent.
    /// </summary>
    public SlidePreset? Warp { get; set; }

    /// <summary>The edges the text is bent into where a file gives them itself (Fontwork); null for none.</summary>
    public SlideTextEdges? Edges { get; set; }

    /// <summary>Whether the text is bent into a shape (<see cref="Warp"/> or <see cref="Edges"/>).</summary>
    public bool IsBent => Warp is not null || Edges is not null;

    /// <summary>The letters as solids of their own (DrawingML a:sp3d of a:bodyPr); null for flat ones.</summary>
    public SlideThreeD? ThreeD { get; set; }

    public bool IsEmpty => Paragraphs.All(p => p.Inlines.Count == 0);
}

/// <summary>The lines bent text goes along or between, in the coordinates of its box.</summary>
/// <param name="Follows">A line of text runs along each; else each two are the top and the bottom of a band the text fills.</param>
internal sealed record SlideTextEdges(IReadOnlyList<SKPath> Paths, bool Follows);

/// <summary>
/// How the letters of a run are drawn where one opaque colour doesn't say it: in a gradient, pattern, picture or
/// see-through colour, or outlined. A gradient or picture spans all the text of a frame that has the same paint.
/// </summary>
/// <param name="Fill">What fills them; null for the run's own colour, or nothing (<paramref name="Hollow"/>).</param>
/// <param name="Line">Their outline, along their edges; null for none.</param>
/// <param name="Hollow">Nothing fills them.</param>
internal sealed record SlideTextPaint(SlideFill? Fill, SlideLine? Line, bool Hollow = false);

/// <summary>Letters as outlines, filled and stroked by the slide renderer.</summary>
/// <param name="Box">What a gradient, pattern or picture of theirs spans.</param>
internal sealed record SlideLetters(SKPath Path, SlideFill? Fill, SlideLine? Line, SKRect Box);

/// <summary>A fill: solid, gradient, picture or pattern.</summary>
internal abstract record SlideFill;

internal sealed record SolidFill(SKColor Color) : SlideFill;

/// <summary>A colour at a place along a gradient (0–1).</summary>
internal readonly record struct GradientStop(float Position, SKColor Color);

internal enum GradientShape
{
    /// <summary>Along a straight line at <see cref="GradientFill.Angle"/>.</summary>
    Linear,

    /// <summary>Outwards from the focus rectangle in circles.</summary>
    Circle,

    /// <summary>
    /// Outwards from the focus rectangle in rectangles (DrawingML path rect and shape): each between the focus rectangle
    /// (the first stop) and the box (the last), their corners on the lines from the focus rectangle's to the box's.
    /// </summary>
    Rectangle,

    /// <summary>Outwards from the focus in ellipses of the box's proportions, the last through its corners (ODF ellipsoid, SVG radial).</summary>
    Ellipse,
}

/// <param name="Angle">Degrees clockwise from left-to-right (linear gradients).</param>
/// <param name="Scaled">The angle is that of the unit square, stretched with the box (DrawingML lin scaled).</param>
/// <param name="Focus">Where the colours start, as fractions of the box (left, top, right, bottom insets).</param>
/// <param name="RotateWithShape">The gradient turns with the shape.</param>
internal sealed record GradientFill(IReadOnlyList<GradientStop> Stops, GradientShape Shape, float Angle, bool Scaled, SKRect Focus,
    bool RotateWithShape = true) : SlideFill;

/// <summary>A picture's encoded bytes (PNG, JPEG, GIF, BMP, TIFF, EMF, WMF), or what makes them when they're first asked for.</summary>
internal sealed class SlideImage
{
    private byte[]? _data;
    private readonly Func<byte[]>? _make;

    public SlideImage(byte[] data) => _data = data;

    public SlideImage(Func<byte[]> make) => _make = make;

    public byte[] Data => _data ??= _make?.Invoke() ?? [];
}

/// <summary>Colour changes of a picture.</summary>
/// <param name="Alpha">Opacity, 1 = as it is.</param>
/// <param name="BiLevel">Black and white at this luminance threshold (0–1); null = off.</param>
/// <param name="Duotone">The picture's luminance mapped between two colours; null = off.</param>
/// <param name="Brightness">−1…1 added to each channel.</param>
/// <param name="Contrast">−1…1: 0 as it is.</param>
internal sealed record PictureEffects(float Alpha = 1, bool Grayscale = false, float? BiLevel = null, (SKColor Dark, SKColor Light)? Duotone = null,
    float Brightness = 0, float Contrast = 0)
{
    public static readonly PictureEffects None = new();

    public bool IsNone => this == None;
}

/// <summary>A picture filling a box.</summary>
/// <param name="Crop">The part of the picture used, as insets in fractions of its size (negative insets add room).</param>
/// <param name="Stretch">Where the used part goes, as insets in fractions of the box (DrawingML fillRect).</param>
/// <param name="Tile">Repeat the picture at its own size instead of stretching it; null = stretched.</param>
internal sealed record PictureFill(SlideImage Image, SKRect Crop, SKRect Stretch, PictureTile? Tile = null, PictureEffects? Effects = null) : SlideFill;

/// <summary>A tiled picture: offset and scale of the tiles, mirroring, and the corner they align to.</summary>
internal sealed record PictureTile(float OffsetX, float OffsetY, float ScaleX, float ScaleY, bool FlipX, bool FlipY, string Align);

/// <summary>A two-colour pattern (DrawingML prstPatt names: pct50, horz, diagCross, ...).</summary>
internal sealed record PatternFill(string Preset, SKColor Foreground, SKColor Background) : SlideFill;

/// <summary>An arrowhead or other mark at a line's end.</summary>
internal enum LineEndKind
{
    None,
    Triangle,
    Stealth,
    Diamond,
    Oval,
    Arrow,
}

/// <param name="Width">Width as a multiple of the line width (2, 3 or 5 in DrawingML).</param>
/// <param name="Length">Length as a multiple of the line width.</param>
internal readonly record struct LineEnd(LineEndKind Kind, float Width = 3, float Length = 3)
{
    public static readonly LineEnd None = new(LineEndKind.None);
}

internal enum LineCompound
{
    Single,
    Double,
    ThickThin,
    ThinThick,
    Triple,
}

/// <summary>A line (outline) of a shape or a table border.</summary>
/// <param name="Dash">Dash and gap lengths as multiples of the width; null = solid.</param>
internal sealed record SlideLine(SlideFill Fill, float Width, float[]? Dash = null, SKStrokeCap Cap = SKStrokeCap.Butt,
    SKStrokeJoin Join = SKStrokeJoin.Round, LineEnd Head = default, LineEnd Tail = default, LineCompound Compound = LineCompound.Single)
{
    /// <summary>The width a hairline (0) is drawn at.</summary>
    public const float Hairline = 0.5f;
}
