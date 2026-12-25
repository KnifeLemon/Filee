// Form controls of a binary HWP (push button, check box, radio button, combo box, edit box) as their HWPX elements.

using Filee.Engines.Hwp.Hwpx;

namespace Filee.Engines.Hwp.Binary;

internal sealed partial class HwpToHwpx
{
    /// <summary>
    /// Writes a form control from the properties in the record under it (<see cref="FormProperties"/>). False, with
    /// nothing written, when it has none that can be read or is of a kind that isn't known.
    /// </summary>
    private bool FormControl(HwpRecord control, RecordReader r)
    {
        if (control.Children.FirstOrDefault(c => c.Tag == HwpTag.FormObject) is not { } record)
            return false;
        var form = record.Reader();
        if (!FormProperties.Kinds.TryGetValue(ControlId(form.U32()), out var element))
            return false;
        form.Skip(8); // the kind again, and the length of the text as a DWORD
        var properties = FormProperties.Parse(form.Text());
        if (properties.IsEmpty)
            return false;

        _budget.Object();
        var common = ObjectCommon.Read(ref r);
        var (shared, characters) = (properties.Set("CommonSet"), properties.Set("CharShapeSet"));
        Start(Hp, element);
        ObjectAttributes(common);
        var text = element switch
        {
            "comboBox" => ComboBox(properties.Set("ComboBoxSet")),
            "edit" => Edit(properties.Set("EditSet")),
            _ => Button(properties.Set("ButtonSet")),
        };
        Attr("name", shared.Text("Name"));
        Attr("foreColor", Color((uint)shared.Number("ForeColor")));
        Attr("backColor", Color((uint)shared.Number("BackColor", 0xFFFFFF)));
        Attr("groupName", shared.Text("GroupName"));
        Attr("tabStop", shared.Flag("TabStop", true));
        Attr("editable", shared.Flag("Editable", true));
        Attr("tabOrder", shared.Number("TabOrder"));
        Attr("enabled", shared.Flag("Enabled", true));
        Attr("borderTypeIDRef", shared.Number("BorderType"));
        Attr("drawFrame", shared.Flag("DrawFrame", true));
        Attr("printable", shared.Flag("Printable", true));
        Attr("command", shared.Text("Command"));
        Empty(Hp, "formCharPr", ("charPrIDRef", characters.Number("CharShapeID")), ("followContext", characters.Flag("FollowContext")),
            ("autoSz", characters.Flag("AutoSize")), ("wordWrap", characters.Flag("WordWrap")));
        if (text is not null)
        {
            Start(Hp, "text");
            _x.WriteString(Clean(text));
            End();
        }
        SizeAndPosition(common);
        End();
        return true;
    }

    private string? Button(FormProperties button)
    {
        Attr("caption", button.Text("Caption"));
        Attr("value", Named(FormProperties.Values, button.Number("Value")));
        Attr("radioGroupName", button.Text("RadioGroupName"));
        Attr("triState", button.Flag("TriState"));
        Attr("backStyle", Named(FormProperties.BackStyles, button.Number("BackStyle", 1)));
        return null;
    }

    /// <summary>A combo box shows the text it holds; the record has no list of the others.</summary>
    private string? ComboBox(FormProperties combo)
    {
        Attr("listBoxRows", combo.Number("ListBoxRows"));
        Attr("listBoxWidth", combo.Number("ListBoxWidth"));
        Attr("editEnable", combo.Flag("EditEnable", true));
        Attr("selectedValue", combo.Text("Text"));
        return null;
    }

    private string Edit(FormProperties edit)
    {
        Attr("multiLine", edit.Flag("MultiLine"));
        Attr("passwordChar", edit.Text("PasswordChar"));
        Attr("maxLength", edit.Number("MaxLength", int.MaxValue));
        Attr("scrollBars", Named(FormProperties.ScrollBars, edit.Number("ScrollBars")));
        Attr("tabKeyBehavior", Named(FormProperties.TabKeyBehaviors, edit.Number("TabKeyBehavior")));
        Attr("numOnly", edit.Flag("Number"));
        Attr("readOnly", edit.Flag("ReadOnly"));
        Attr("alignText", Named(FormProperties.TextAligns, edit.Number("AlignText")));
        return edit.Text("Text");
    }

    private static string Named(string[] names, long value) => names[value >= 0 && value < names.Length ? value : 0];
}
