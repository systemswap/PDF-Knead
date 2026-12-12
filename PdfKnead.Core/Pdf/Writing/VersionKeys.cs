using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Core.Pdf.Writing;

/// <summary>
/// Keys that do not belong to the version written (docs/FEHLERGEDAECHTNIS.md, No. 702; found by the runs of all ways to write against the
/// file-format model): each object is written without them, in its direct parts as well. Decided per key — leave out what the version does
/// not know and what carries nothing a reader of it would miss; raise the version (<see cref="PdfWriter"/>'s content version, No. 553) where
/// content would change; keep what carries meaning a reader of the lower version simply passes over:
/// <list type="bullet">
/// <item>below 1.5: /Tabs of a page (tab order only) and /FontDescriptor of a Type 3 font go — not /Tabs /S of a tagged copy: PDF/UA asks
/// for it on every page with annotations (ISO 14289-1, 7.18.3), a reader of 1.4 passes over it (docs/FEHLERGEDAECHTNIS.md, No. 921); field flags of PDF 1.5 (do not spell-check,
/// do not scroll, comb, rich text, radios in unison, commit on selection change) raise the version to 1.5 — with PDF/A (fixed version)
/// they are cleared;</item>
/// <item>below 2.0: /UseBlackPtComp and /HTO of a graphics state go; /AF, /NS and /Namespaces stay (PDF/A-3 needs associated files, the
/// namespaces carry what the structure means);</item>
/// <item>2.0: the deprecated /ProcSet, /Name of fonts (not of Type 3 fonts, No. 812) and XObjects, /CharSet and /CIDSet of font descriptors, /Suspects, /NeedsRendering
/// and the XFA of a form that has fields of its own go; /PS and /Subtype2 leave a form (PostScript XObjects leave the resources in PdfWriter), /TR and /TR2 a
/// graphics state where they are transfer functions (not the /TR of a soft mask, nor that of a role map: No. 1135), /BM as an array becomes the name that counts, CalCMYK becomes DeviceCMYK (No. 1127); the
/// document information dictionary stays (deprecated, not forbidden, and what it says may stand nowhere else); /OPI of images and forms goes
/// (deprecated in ISO 32000-2, 8.9.5.1 and 8.10.2: OPI is for prepress proxies, nothing a reader shows; docs/FEHLERGEDAECHTNIS.md, No. 1131).</item>
/// <item>every version: a form whose /Type is not XObject gets /Type /XObject (8.10.2: where given, it is XObject) — the display never reads the
/// /Type of a form, nothing changes in its meaning (No. 1131).</item>
/// </list>
/// </summary>
internal static class VersionKeys
{
    /// <summary>Depth of a walk through nested direct objects (dictionaries and arrays); deeper values are not looked at.</summary>
    private const int MaxObjectDepth = 32;

    private static readonly PdfName Type = PdfName.Get("Type"), Subtype = PdfName.Get("Subtype"), Tabs = PdfName.Get("Tabs"),
        FontDescriptor = PdfName.Get("FontDescriptor"), Ff = PdfName.Get("Ff"), UseBlackPtComp = PdfName.Get("UseBlackPtComp"), Hto = PdfName.Get("HTO"),
        ProcSet = PdfName.Get("ProcSet"), Name = PdfName.Get("Name"), CharSet = PdfName.Get("CharSet"), CidSet = PdfName.Get("CIDSet"),
        Suspects = PdfName.Get("Suspects"), NeedsRendering = PdfName.Get("NeedsRendering"), Xfa = PdfName.Get("XFA"), Fields = PdfName.Get("Fields"),
        FT = PdfName.Get("FT"), Ps = PdfName.Get("PS"), Subtype2 = PdfName.Get("Subtype2"), Tr = PdfName.Get("TR"),
        Tr2 = PdfName.Get("TR2"), Bm = PdfName.Get("BM"), DeviceCmyk = PdfName.Get("DeviceCMYK"), Process = PdfName.Get("Process"),
        ColorSpaceKey = PdfName.Get("ColorSpace"), Opi = PdfName.Get("OPI"), XObjectType = PdfName.Get("XObject"),
        FunctionType = PdfName.Get("FunctionType");

    /// <summary>
    /// Field flags introduced with PDF 1.5 (bits 25 to 27, 1-based): Comb and RichText of a text field (ISO 32000-2, Table 231), RadiosInUnison
    /// of a button field (Table 229), CommitOnSelChange of a choice field (Table 233).
    /// </summary>
    /// <remarks>
    /// Bits 23 and 24 (DoNotSpellCheck, DoNotScroll) are of PDF 1.4, the lowest version written, and stay out of this mask: with them in it,
    /// a file saved as 1.4 was raised to 1.5 for nothing and a conversion to PDF/A-1 cleared the two flags (docs/FEHLERGEDAECHTNIS.md, No. 1339).
    /// </remarks>
    private const long Flags15 = (1L << 24) | (1L << 25) | (1L << 26);

    /// <summary>
    /// The object as the version has it; the object itself if nothing changes.
    /// </summary>
    /// <param name="obj">The object to write.</param>
    /// <param name="version">The version written (1.4 … 2.0).</param>
    /// <param name="pdfA">PDF/A: the version is fixed, nothing raises it.</param>
    /// <param name="needs">Notes that the content needs a higher version (version, reason).</param>
    /// <param name="structureOrder">The copy is tagged: a page's /Tabs /S (tab order of the structure) stays below 1.5.</param>
    public static PdfObject Filter(PdfObject obj, PdfVersion version, bool pdfA, Action<PdfVersion, string> needs, bool structureOrder = false)
    {
        // what the version written has, and what it has left behind (the table of the versions, PdfFeatures)
        bool Has(PdfFeature feature) => PdfFeatures.Has(feature, version);
        bool Outdated(PdfFeature feature) => PdfFeatures.Outdated(feature, version);
        var calCmykGone = Outdated(PdfFeature.CalCmyk);
        return Walk(obj, 0);

        PdfObject Walk(PdfObject value, int depth)
        {
            if (depth > MaxObjectDepth) return value;
            switch (value)
            {
                case PdfStream stream:
                    return Dict(stream.Dictionary, depth, true) is { } changedDict ? WithDictionary(stream, changedDict) : stream;
                case PdfDictionary dict:
                    return Dict(dict, depth, false) ?? dict;
                // CalCMYK, never more than DeviceCMYK, is not in 2.0 (ISO 32000-2, 8.6.5.1; No. 1127)
                case PdfArray { Count: >= 1 } cal when calCmykGone && cal[0] is PdfName { Value: "CalCMYK" }:
                    return DeviceCmyk;
                case PdfName { Value: "CalCMYK" } when calCmykGone && depth > 0:
                    return DeviceCmyk;
                case PdfArray array:
                    List<PdfObject>? items = null;
                    for (var i = 0; i < array.Count && i < PdfLimits.MaxArrayItems; i++)
                    {
                        var item = array[i];
                        if (item is not (PdfDictionary or PdfArray)) continue;
                        var walked = Walk(item, depth + 1);
                        if (ReferenceEquals(walked, item)) continue;
                        if (items is null)
                        {
                            items = new List<PdfObject>(array.Count);
                            for (var k = 0; k < array.Count; k++) items.Add(array[k]);
                        }
                        items[i] = walked;
                    }
                    return items is null ? array : new PdfArray(items);
                default:
                    return value;
            }
        }

        // a dictionary without what the version does not have; null if nothing changes (direct parts walked as well, references not followed)
        PdfDictionary? Dict(PdfDictionary dict, int depth, bool stream)
        {
            List<PdfName>? drop = null;
            List<(PdfName Key, PdfObject Value)>? set = null;
            var type = dict.GetRaw(Type) is PdfName t ? t.Value : null;
            var subtype = dict.GetRaw(Subtype) is PdfName s ? s.Value : null;
            void Drop(PdfName key)
            {
                if (dict.ContainsKey(key)) (drop ??= []).Add(key);
            }
            // visibility expressions are of PDF 1.6 (ISO 32000-2, 8.11.2.2): named, not dropped; locked layers in the catalogue
            // (docs/FEHLERGEDAECHTNIS.md, No. 1124)
            if (!Has(PdfFeature.VisibilityExpressions) && !pdfA && type == "OCMD" && dict.GetRaw(PdfName.Get("VE")) is not null and not PdfNull)
                needs(PdfFeatures.Since(PdfFeature.VisibilityExpressions), Localization.Tr.T("Ebenen (Sichtbarkeitsausdrücke, gesperrte Ebenen)"));
            if (!Has(PdfFeature.PageTabOrder) && type == "Page" && !(structureOrder && dict.GetRaw(Tabs) is PdfName { Value: "S" })) Drop(Tabs);
            if (!Has(PdfFeature.Type3FontDescriptor) && subtype == "Type3") Drop(FontDescriptor);
            if (!Has(PdfFeature.FieldFlagsOf15) && dict.GetRaw(Ff) is PdfInteger flags && (flags.Value & Flags15) != 0 &&
                (dict.ContainsKey(FT) || dict.ContainsKey(PdfName.Get("T")) || dict.ContainsKey(PdfName.Kids)))
            {
                if (pdfA) (set ??= []).Add((Ff, PdfInteger.Of(flags.Value & ~Flags15)));
                else needs(PdfFeatures.Since(PdfFeature.FieldFlagsOf15), Localization.Tr.T("Formularfeld-Eigenschaften"));
            }
            // keys of a graphics state only
            if (!Has(PdfFeature.BlackPointCompensationKey)) Drop(UseBlackPtComp);
            if (!Has(PdfFeature.HalftoneOriginKey)) Drop(Hto);
            if (Outdated(PdfFeature.ProcSet)) Drop(ProcSet);
            // not that of a Type 3 font: ISO 32000-2 deprecates /Name in Table 109 (simple fonts) but not in Table 110, and the model asks
            // its descriptor's /FontName to equal it — it is the font's only name (docs/FEHLERGEDAECHTNIS.md, No. 812)
            if (type == "Font" && subtype != "Type3" && Outdated(PdfFeature.FontName)) Drop(Name);
            if ((type == "XObject" || subtype is "Image" or "Form" or "PS") && Outdated(PdfFeature.XObjectName)) Drop(Name);
            if (type == "FontDescriptor" || dict.ContainsKey(PdfName.Get("FontFile")) || dict.ContainsKey(PdfName.Get("FontFile2")) ||
                dict.ContainsKey(PdfName.Get("FontFile3")) || dict.ContainsKey(PdfName.Get("Ascent")))
            {
                if (Outdated(PdfFeature.FontDescriptorCharSet)) Drop(CharSet);
                if (Outdated(PdfFeature.FontDescriptorCidSet)) Drop(CidSet);
            }
            if (Outdated(PdfFeature.Suspects)) Drop(Suspects);
            if (Outdated(PdfFeature.NeedsRendering)) Drop(NeedsRendering);
            // deprecated or gone in 2.0 (No. 1127): PostScript in forms (ISO 32000-2, 8.10.2), transfer functions of a graphics state
            // (Table 57; the /TR of a soft mask is another thing and stays), a blend mode as an array of choices (11.3.5) — the name the
            // display takes
            if (subtype == "Form" && Outdated(PdfFeature.FormPostScript))
            {
                Drop(Ps);
                Drop(Subtype2);
            }
            // only where the value is a transfer function: a dictionary without /Type is also a role map or a class map, whose /TR is the
            // table row of the structure (docs/FEHLERGEDAECHTNIS.md, No. 1135)
            if (Outdated(PdfFeature.TransferFunctions) && subtype is null && (type is null or "ExtGState") && !PdfACheck.IsSoftMask(dict))
            {
                if (dict.GetRaw(Tr) is { } tr && IsTransfer(tr, dict, true)) Drop(Tr);
                if (dict.GetRaw(Tr2) is { } tr2 && IsTransfer(tr2, dict, true)) Drop(Tr2);
            }
            if (Outdated(PdfFeature.BlendModeArray) && dict.GetRaw(Bm) is PdfArray choices)
                (set ??= []).Add((Bm, PdfName.Get(Content.BlendModes.Name(Content.BlendModes.From(choices)))));
            // /Compatible is deprecated in 2.0: a writer names /Normal (ISO 32000-2, 11.3.5.2; docs/FEHLERGEDAECHTNIS.md, No. 1253)
            else if (Outdated(PdfFeature.BlendModeCompatible) && dict.GetRaw(Bm) is PdfName { Value: "Compatible" }) (set ??= []).Add((Bm, PdfName.Get("Normal")));
            // OPI of images and forms is deprecated (ISO 32000-2, 8.9.5.1, 8.10.2): proxies for prepress, which no reader shows (No. 1131)
            if (subtype is "Image" or "Form" && Outdated(PdfFeature.OpiDictionaries)) Drop(Opi);
            // NChannel with Lab as its process space: allowed in 1.x, not in 2.0 (ISO 32000-2, 8.6.6.5) — written as plain DeviceN attributes, its
            // components become ordinary colorants through the tint transform, as the display draws them (docs/FEHLERGEDAECHTNIS.md, No. 1128)
            if (subtype == "NChannel" && Outdated(PdfFeature.NChannelLabProcess) && dict.GetRaw(Process) is PdfDictionary process
                && process.GetRaw(ColorSpaceKey) is PdfName { Value: "Lab" } or PdfArray { Count: >= 1 } and [PdfName { Value: "Lab" }, ..])
            {
                Drop(Process);
                (set ??= []).Add((Subtype, PdfName.Get("DeviceN")));
            }
            if (Outdated(PdfFeature.XfaForms) && dict.ContainsKey(Xfa) && dict.Get(Fields) is PdfArray { Count: > 0 }) Drop(Xfa);
            // a form with another /Type than XObject (ISO 32000-2, 8.10.2), in every version: the display does not read it, the meaning stays
            // (No. 1131) — not a tiling pattern that also says /Subtype /Form, which is drawn as a pattern by its /Type
            if (stream && subtype == "Form" && dict.GetRaw(Type) is PdfName { Value: not "XObject" } && !dict.ContainsKey(PdfName.Get("PatternType")))
                (set ??= []).Add((Type, XObjectType));
            PdfDictionary? copy = null;
            PdfDictionary Copy()
            {
                if (copy is not null) return copy;
                copy = new PdfDictionary(dict.Count) { Resolver = dict.Resolver };
                foreach (var (key, item) in dict.Entries) copy.Set(key, item);
                return copy;
            }
            if (drop is not null)
                foreach (var key in drop) Copy().Remove(key);
            if (set is not null)
                foreach (var (key, value) in set) Copy().Set(key, value);
            // direct parts: resources, graphics states, the mark information, an inline form dictionary …
            foreach (var (key, item) in (copy ?? dict).Entries.ToList())
            {
                if (item is not (PdfDictionary or PdfArray) || item is PdfStream) continue;
                var walked = Walk(item, depth + 1);
                if (!ReferenceEquals(walked, item)) Copy().Set(key, walked);
            }
            return copy;
        }
    }

    /// <summary>
    /// Whether a value is what /TR or /TR2 of a graphics state holds (ISO 32000-2, Table 57): a function, an array of four functions or names,
    /// /Identity, or /Default (only /TR2 has it, a reader passes over it in /TR as well) — not the name of a structure type or an attribute
    /// object. A reference that cannot be followed here (one the writer already gave its number in the output, or one without a document) counts
    /// when its owner is a graphics state by its keys: /Type /ExtGState, or another key of Table 57 beside the transfer functions.
    /// </summary>
    private static bool IsTransfer(PdfObject value, PdfDictionary owner, bool arrayAllowed)
    {
        if (value is PdfReference r && owner.Resolver is { } resolver) value = resolver.Resolve(r.Id);
        return value switch
        {
            PdfName { Value: "Identity" or "Default" } => true,
            PdfDictionary d => d.ContainsKey(FunctionType),
            PdfStream s => s.Dictionary.ContainsKey(FunctionType),
            PdfArray { Count: 4 } a when arrayAllowed => a.All(item => IsTransfer(item, owner, false)),
            PdfReference or OutputReference => IsGraphicsState(owner),
            _ => false,
        };
    }

    // a graphics state by its keys (ISO 32000-2, Table 57): its /Type, or a key it alone has beside /TR and /TR2
    private static bool IsGraphicsState(PdfDictionary dict) =>
        dict.GetRaw(Type) is PdfName { Value: "ExtGState" } || dict.Entries.Any(e => GraphicsStateKeys.Contains(e.Key.Value));

    private static readonly HashSet<string> GraphicsStateKeys =
    [
        "LW", "LC", "LJ", "ML", "D", "RI", "OP", "op", "OPM", "Font", "BG", "BG2", "UCR", "UCR2", "HT", "FL", "SM", "SA", "BM", "SMask", "CA", "ca",
        "AIS", "TK", "UseBlackPtComp", "HTO",
    ];

    private static PdfStream WithDictionary(PdfStream stream, PdfDictionary dict) =>
        stream.RawData is { } data ? new PdfStream(dict, data) : new PdfStream(dict, stream.DataOffset, stream.DataLength, stream.Id);
}
