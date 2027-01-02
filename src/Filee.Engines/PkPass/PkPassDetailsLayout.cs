// The back of a pass as a second PDF page (and its layout): the title, the organization and style, the back fields
// with their values wrapped to the page, and the NFC payload when the pass has one. White page, dark text.

using SkiaSharp;

namespace Filee.Engines.PkPass;

/// <summary>Lays out the back of a pass for its PDF details page.</summary>
internal sealed class PkPassDetailsLayout
{
    public const float PageWidth = 375f;

    private const float Padding = 22f;
    private static readonly SKColor TitleColor = new(0x11, 0x11, 0x11);
    private static readonly SKColor ValueColor = new(0x22, 0x22, 0x22);
    private static readonly SKColor LabelColor = new(0x55, 0x55, 0x55);

    public float Height { get; private set; }
    public List<PkPassTextBlock> Texts { get; } = [];

    public static PkPassDetailsLayout Build(PkPassFile pass)
    {
        var layout = new PkPassDetailsLayout();
        var left = Padding;
        var contentWidth = PageWidth - (Padding * 2);
        var y = Padding;

        var title = PkPassText.Place(left, y, contentWidth, pass.Description, PkPassText.Bold, 20f, TitleColor, PkPassTextAlignment.Left, 1.15f);
        layout.Texts.Add(title);
        y += title.Height + 3f;
        var subtitleText = string.IsNullOrWhiteSpace(pass.OrganizationName) ? pass.StyleName : $"{pass.OrganizationName} · {pass.StyleName}";
        var subtitle = PkPassText.Place(left, y, contentWidth, subtitleText, PkPassText.Regular, 12f, LabelColor, PkPassTextAlignment.Left, 1.2f);
        layout.Texts.Add(subtitle);
        y += subtitle.Height + 12f;

        if (pass.BackFields.Count > 0)
        {
            y = LayoutSection(layout, "Back of pass", pass.BackFields, y, contentWidth);
        }
        if (pass.Nfc is { } nfc)
        {
            y += 4f;
            var heading = PkPassText.Place(left, y, contentWidth, "NFC", PkPassText.Bold, 11f, LabelColor, PkPassTextAlignment.Left, 1.15f);
            layout.Texts.Add(heading);
            y += heading.Height + 5f;
            var message = PkPassText.Place(left, y, contentWidth, nfc.Message, PkPassText.Regular, 13f, ValueColor, PkPassTextAlignment.Left, 1.2f);
            layout.Texts.Add(message);
            y += message.Height + 6f;
            if (nfc.RequiresAuthentication)
            {
                var auth = PkPassText.Place(left, y, contentWidth, "Requires authentication", PkPassText.Regular, 11f, LabelColor, PkPassTextAlignment.Left, 1.2f);
                layout.Texts.Add(auth);
                y += auth.Height;
            }
        }
        layout.Height = y + Padding;
        return layout;
    }

    private static float LayoutSection(PkPassDetailsLayout layout, string headingText, IReadOnlyList<PkPassField> fields, float y, float width)
    {
        var heading = PkPassText.Place(Padding, y, width, headingText, PkPassText.Bold, 11f, LabelColor, PkPassTextAlignment.Left, 1.15f);
        layout.Texts.Add(heading);
        y += heading.Height + 5f;
        foreach (var field in fields)
        {
            if (!string.IsNullOrWhiteSpace(field.Label))
            {
                var label = PkPassText.Place(Padding, y, width, field.Label, PkPassText.Bold, 10.5f, LabelColor, PkPassTextAlignment.Left, 1.15f);
                layout.Texts.Add(label);
                y += label.Height + 1.5f;
            }
            if (!string.IsNullOrWhiteSpace(field.Value))
            {
                var value = PkPassText.Place(Padding, y, width, field.Value, PkPassText.Regular, 13f, ValueColor, PkPassTextAlignment.Left, 1.2f);
                layout.Texts.Add(value);
                y += value.Height;
            }
            y += 7f;
        }
        return y - 7f;
    }

    public static void Draw(SKCanvas canvas, PkPassDetailsLayout layout)
    {
        canvas.Clear(SKColors.White);
        foreach (var text in layout.Texts)
            PkPassText.Draw(canvas, text);
    }
}
