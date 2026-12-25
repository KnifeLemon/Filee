// Form controls as HWP 5.0 records: the object's common properties and, under them, the property text FormProperties reads.

using System.Xml.Linq;
using Filee.Engines.Hwp.Hwpx;

namespace Filee.Engines.Hwp.Binary;

internal sealed partial class HwpxToHwp
{
    /// <summary>The kind of an HWPX form control as its HWP record names it; null for other elements, list boxes and scroll bars.</summary>
    private static string? FormKind(XElement element) =>
        FormProperties.Kinds.FirstOrDefault(k => k.Value == element.Name.LocalName).Key;

    private void FormControl(XElement control, string kind, int level, List<Rec> records)
    {
        _budget.Object();
        var characters = Child(control, "formCharPr");
        var properties = new FormPropertyText()
            .Set("CommonSet", new FormPropertyText()
                .Text("Name", Attr(control, "name") ?? "")
                .Int("ForeColor", Color(control, "foreColor", 0)).Int("BackColor", Color(control, "backColor", 0xFFFFFF))
                .Text("GroupName", Attr(control, "groupName") ?? "")
                .Bool("TabStop", Flag(control, "tabStop", true)).Int("TabOrder", Int(control, "tabOrder"))
                .Bool("Enabled", Flag(control, "enabled", true)).Int("BorderType", Int(control, "borderTypeIDRef"))
                .Bool("DrawFrame", Flag(control, "drawFrame", true)).Text("Command", Attr(control, "command") ?? "")
                .Bool("Editable", Flag(control, "editable", true)).Bool("Printable", Flag(control, "printable", true)))
            .Set("CharShapeSet", new FormPropertyText()
                .Int("CharShapeID", _charShapes[Attr(characters, "charPrIDRef")]).Bool("FollowContext", Flag(characters, "followContext"))
                .Bool("AutoSize", Flag(characters, "autoSz")).Bool("WordWrap", Flag(characters, "wordWrap")));
        switch (kind)
        {
            case "+cob":
                properties.Set("ComboBoxSet", new FormPropertyText()
                    .Int("ListBoxRows", Int(control, "listBoxRows")).Text("Text", HwpxReader.ComboBoxText(control), 24_000)
                    .Int("ListBoxWidth", Int(control, "listBoxWidth")).Bool("EditEnable", Flag(control, "editEnable", true)));
                break;
            case "+edt":
                properties.Set("EditSet", new FormPropertyText()
                    .Text("Text", Child(control, "text")?.Value ?? "", 24_000).Bool("MultiLine", Flag(control, "multiLine"))
                    .Text("PasswordChar", Attr(control, "passwordChar") ?? "").Int("MaxLength", Int(control, "maxLength", int.MaxValue))
                    .Int("ScrollBars", Number(control, "scrollBars", FormProperties.ScrollBars))
                    .Int("TabKeyBehavior", Number(control, "tabKeyBehavior", FormProperties.TabKeyBehaviors))
                    .Bool("Number", Flag(control, "numOnly")).Bool("ReadOnly", Flag(control, "readOnly"))
                    .Int("AlignText", Number(control, "alignText", FormProperties.TextAligns)));
                break;
            default:
                var button = new FormPropertyText().Text("Caption", Attr(control, "caption") ?? "");
                if (kind == "+rbt")
                    button.Text("RadioGroupName", Attr(control, "radioGroupName") ?? "");
                if (kind != "+pbt")
                {
                    button.Int("Value", Number(control, "value", FormProperties.Values)).Bool("TriState", Flag(control, "triState"))
                        .Int("BackStyle", Number(control, "backStyle", FormProperties.BackStyles, 1));
                }
                properties.Set("ButtonSet", button);
                break;
        }

        var text = properties.ToString();
        records.Add(new Rec(HwpTag.CtrlHeader, level, ObjectCommon("form", control)));
        records.Add(new Rec(HwpTag.FormObject, level + 1,
            new RecordData().U32(ControlId(kind)).U32(ControlId(kind)).U32((uint)text.Length).Text(text)));
    }

    /// <summary>The number of a named value; some producers write the number itself.</summary>
    private static int Number(XElement control, string attribute, string[] names, int fallback = 0)
    {
        var index = Array.IndexOf(names, Attr(control, attribute));
        return index >= 0 ? index : Math.Clamp(Int(control, attribute, fallback), 0, names.Length - 1);
    }
}
