namespace PdfKnead.Core.Pdf.Editing;

/// <summary>
/// Linked fields (KONZEPT.md, section 5.4a): fields of one kind with the same full name share their value — in the file they are one field
/// with several widgets (ISO 32000-2, 12.7.4). Radio buttons share their name on purpose (a group), signature fields and push buttons are
/// never linked.
/// </summary>
public static class FieldLinks
{
    /// <summary>Whether fields of this kind can be linked by their name.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>True for text, check box, combo box and list box.</returns>
    public static bool Linkable(FormFieldKind kind) => kind is FormFieldKind.Text or FormFieldKind.CheckBox or FormFieldKind.ComboBox or FormFieldKind.ListBox;

    /// <summary>
    /// The full name of a field of another program as it currently applies: renamed, the own part is new and the names of the parents stay.
    /// </summary>
    /// <param name="foreign">The widget.</param>
    /// <returns>The full name; empty if it is no field.</returns>
    public static string CurrentName(ForeignAnnotation foreign)
    {
        if (FormField.Of(foreign) is not { } field) return "";
        if (foreign.Spec is { } spec && FieldSpec.Of(foreign) is { } original && spec.Name != original.Name)
            return field.Name.Length > original.Name.Length && field.Name.EndsWith(original.Name, StringComparison.Ordinal)
                ? field.Name[..^original.Name.Length] + spec.Name
                : spec.Name;
        return field.Name;
    }

    /// <summary>
    /// Whether fields of one name and kind carry one value, as the one field they become carries one: text fields and lists show the same
    /// value; of check boxes at most one on state is chosen, and no box with that on state is off. Fields that carry different values are
    /// not linked — linked, all but one would lose theirs (docs/FEHLERGEDAECHTNIS.md, No. 1341).
    /// </summary>
    /// <param name="fields">The fields: new ones and widgets of the document.</param>
    /// <returns>True if they can be one field without a value being lost; true for fewer than two.</returns>
    public static bool ShareOneValue(IReadOnlyList<PageElement> fields)
    {
        if (fields.Count < 2) return true;
        if (Look(fields[0]).Kind == FormFieldKind.CheckBox)
        {
            string? chosen = null;
            foreach (var field in fields)
                if (ValueOf(field) is { Length: > 0 } state and not "Off")
                {
                    if (chosen is not null && chosen != state) return false;
                    chosen = state;
                }
            return chosen is null || fields.All(f => ValueOf(f) == chosen || Look(f).OnState != chosen);
        }
        var first = ValueOf(fields[0]);
        return fields.All(f => ValueOf(f) == first);
    }

    /// <summary>The value of a field as it currently applies: filled in here, else as the file has it (for a check box its state).</summary>
    private static string ValueOf(PageElement element) => element switch
    {
        FieldElement own => own.Value,
        ForeignAnnotation foreign when FormField.Of(foreign) is { } field => ElementAppearance.ValueOf(foreign, field),
        _ => "",
    };

    /// <summary>The kind of a field as it currently applies, and the state a check box has when it is on.</summary>
    private static (FormFieldKind? Kind, string? OnState) Look(PageElement element) => element switch
    {
        FieldElement own => (own.Spec.Kind, ElementAppearance.OnStateOf(own.Spec)),
        ForeignAnnotation foreign when FormField.Of(foreign) is { } field =>
            (foreign.Spec?.Kind ?? field.Kind, foreign.Spec is { } spec && ElementAppearance.NeedsNewLook(foreign) ? ElementAppearance.OnStateOf(spec) : field.OnState),
        _ => (null, null),
    };
}
