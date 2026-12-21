using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list f12: ITU-T T.801, Annex M — the Desired Reproductions box, boxes inside associations and groupings, the JPX
/// baseline brand, cross-reference fragments and the metadata boxes — written from the sentences of the standard (helpers in M2Tests.f10.cs).
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>The marker of the reproduction data inside the UUID box of <see cref="F12WithReproductions"/>.</summary>
    private static readonly byte[] F12Reproduction = F10Ascii("WIEDERGABEDATEN-DREP");

    /// <summary>
    /// A JPX file with a Desired Reproductions box holding a UUID box of reproduction data, and an XML box of metadata at the top level.
    /// </summary>
    private static byte[] F12WithReproductions()
    {
        var cs = JpxTests.AnnexG.Lossless8(2, 1, [10, 200]);
        byte[] id = [.. Enumerable.Range(0x31, 16).Select(i => (byte)i)];
        return F10JpxFile(F10Box("jp2h", F10IhdrOf(cs), F10Enumerated(17, 1)), F10Box("drep", F10Box("uuid", id, F12Reproduction)),
            F10Box("xml ", F10Ascii("<notiz>Max Mustermann</notiz>")), F10Box("jp2c", cs));
    }

    /// <summary>
    /// ITU-T T.801 (08/2002), M.7.3.2, sentence 4 (a foreign part): a Desired Reproductions box holds the reproduction data, here in a UUID
    /// box. Removing the metadata of the file („Bereinigen: Metadaten“) takes the XML box out and leaves the Desired Reproductions box with
    /// its UUID box as it is — the reproduction data are no metadata.
    /// </summary>
    [Fact]
    public void F12_M732_CleaningMetadata_KeepsTheUuidBoxOfTheReproductions()
    {
        var file = F12WithReproductions();
        var cleaned = ObjectMetadata.Jpx(file);
        Assert.NotNull(cleaned);
        Assert.Equal(-1, cleaned.AsSpan().IndexOf("Mustermann"u8));
        Assert.True(cleaned.AsSpan().IndexOf(F12Reproduction) >= 0, "the UUID box inside the Desired Reproductions box is gone");
    }

    /// <summary>
    /// ITU-T T.801 (08/2002), M.7.3.2, sentence 4 (reach: „Bereinigen: Metadaten“ while saving): the same file as the image of a page, saved
    /// with the metadata removed — the image keeps the UUID box of its Desired Reproductions box, the XML box is gone.
    /// </summary>
    [Fact]
    public void F12_M732_SavedWithMetadataRemoved_KeepsTheUuidBoxOfTheReproductions()
    {
        using var saved = F10Saved(F10PdfWithJpx(F12WithReproductions(), 2, 1), F10Options("save", CleanupItems.Metadata));
        var raw = saved.GetRawStreamData(F10Image(saved));
        Assert.True(raw.AsSpan().IndexOf(F12Reproduction) >= 0, "the UUID box inside the Desired Reproductions box is gone");
        Assert.Equal(-1, raw.AsSpan().IndexOf("Mustermann"u8));
    }

    /// <summary>
    /// ITU-T T.801, M.8, sentences 6, 7 (reader, counter-case): only a JP2 Header box at the top level of the file is the JP2 Header box of
    /// the file. A JP2 Header box that stands only inside an Association box, with a colour specification CMY, does not count: the file has no
    /// colour specification and the samples of its three components come out as they are. Inside a Grouping box it counts as if it stood at
    /// the level of the Grouping box (M.11.25) — the image of the file with the box at the top level —, and the file is reported as damaged.
    /// </summary>
    [Theory]
    [InlineData("association")]
    [InlineData("grouping")]
    public void F12_M8_HeaderBoxOnlyInsideAnAssociationOrGrouping_DoesNotCount(string holder)
    {
        var cs = JpxTests.AnnexG.Lossless8(2, 1, [10, 200], [20, 100], [30, 50]);
        var header = F10Box("jp2h", F10IhdrOf(cs), F10Enumerated(11, 1));
        var box = holder == "association" ? F10Box("asoc", F10Box("lbl ", F10Ascii("Bild")), header) : F10Box("grp ", header);
        var image = F10Decode(F10JpxFile(box, F10Box("jp2c", cs)));
        if (holder == "association")
        {
            Assert.Equal(new byte[] { 10, 20, 30, 200, 100, 50 }, image.Samples);
            return;
        }
        Assert.Equal(F10Decode(F10JpxFile(header, F10Box("jp2c", cs))).Samples, image.Samples);
        Assert.True(image.Truncated);
    }

    /// <summary>
    /// ITU-T T.801, M.9.2, sentence 3 (writer): a file written so that a reader of the JPX baseline can open it lists „jpxb“ in its File Type
    /// box. A codestream of ITU-T T.801 of one or three colours that needs only the non-linearity — an extension M.9.2.3 allows in the
    /// baseline — is framed with „jpxb“ in the compatibility list.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void F12_M92_FramedPart2CodestreamOfTheBaseline_ListsJpxb(int components)
    {
        var cs = F10Codestream(2, 1, [.. Enumerable.Range(0, components).Select(c => F10Level(10 + c, 200 - c))], rsiz: 0x8200,
            main: [F10NltLinear(65535, 8)]);
        var file = PdfAJpeg2000.Wrap(cs);
        Assert.NotNull(file);
        Assert.Equal(components, F10Decode(file).Channels);
        Assert.Contains("jpxb", F10CompatibilityList(file));
    }

    /// <summary>
    /// A JPX file whose first compositing layer takes its colour specification (CMY) from a Cross-Reference box whose fragment lies behind the
    /// Contiguous Codestream box, or — the codestream itself in a fragment of a Media Data box — behind that first Media Data box.
    /// </summary>
    private static byte[] F12FragmentsBehind(string where, byte[] cs)
    {
        byte[] colour = [1, 0, 1, .. F10U32(11)];
        byte[] Fragment(long offset, int length) => F10Box("flst", F10U16(1), F10U32(offset >> 32), F10U32(offset), F10U32(length), F10U16(0));
        byte[] Build(long colourAt, long codestreamAt)
        {
            var head = (byte[])[.. F10Signature, .. F10FileType("jpx ", "jpx "), .. F10Box("jp2h", F10IhdrOf(cs), F10Enumerated(16, 1)),
                .. F10Box("jplh", F10Box("cgrp", F10Box("cref", F10Ascii("colr"), Fragment(colourAt, colour.Length))))];
            return where == "behind the codestream box"
                ? [.. head, .. F10Box("jp2c", cs), .. F10Box("mdat", colour)]
                : [.. head, .. F10Box("ftbl", Fragment(codestreamAt, cs.Length)), .. F10Box("mdat", cs), .. F10Box("mdat", colour)];
        }
        var layout = Build(0, 0);
        var boxes = F10Boxes(layout, 0, layout.Length);
        var media = boxes.Where(b => b.Type == "mdat").ToList();
        return where == "behind the codestream box" ? Build(media[0].Start, 0) : Build(media[1].Start, media[0].Start);
    }

    /// <summary>
    /// ITU-T T.801, M.9.2.6, sentences 1–5 (reader, counter-case): in the JPX baseline the fragments of a cross-reference lie before the
    /// codestream. A file whose fragment lies behind the Contiguous Codestream box, or behind the first Media Data box of a fragmented
    /// codestream, is still read with the box the fragment makes up — the colour specification CMY of the first compositing layer.
    /// </summary>
    [Theory]
    [InlineData("behind the codestream box")]
    [InlineData("behind the first media data box")]
    public void F12_M926_CrossReferenceFragmentBehindTheCodestream_Read(string where)
    {
        var cs = JpxTests.AnnexG.Lossless8(2, 1, [10, 200], [20, 100], [30, 50]);
        var image = F10Decode(F12FragmentsBehind(where, cs));
        Assert.Equal(new byte[] { 245, 235, 225, 55, 155, 205 }, image.Samples);
    }

    /// <summary>A JPX file with a top-level box of <paramref name="type"/> that holds a description.</summary>
    private static byte[] F12WithMetadataBox(string type)
    {
        var cs = JpxTests.AnnexG.Lossless8(2, 1, [10, 200]);
        return F10JpxFile(F10Box("jp2h", F10IhdrOf(cs), F10Enumerated(17, 1)), F10Box(type, F10Ascii("BESCHREIBUNG-Erika-Musterfrau")), F10Box("jp2c", cs));
    }

    /// <summary>
    /// ITU-T T.801, M.11, rows 53 and 55 of the table of boxes: the MPEG-7 Binary box and the Intellectual Property box carry metadata.
    /// „Bereinigen: Metadaten“ takes either out of a JPX file; the image stays the same.
    /// </summary>
    [Theory]
    [InlineData("mp7b")]
    [InlineData("jp2i")]
    public void F12_M11_CleaningMetadata_RemovesMpeg7BinaryAndIntellectualPropertyBoxes(string type)
    {
        var file = F12WithMetadataBox(type);
        var cleaned = ObjectMetadata.Jpx(file);
        Assert.NotNull(cleaned);
        Assert.Equal(-1, cleaned.AsSpan().IndexOf("Musterfrau"u8));
        Assert.Equal(F10Decode(file).Samples, F10Decode(cleaned).Samples);
    }

    /// <summary>
    /// ITU-T T.801, M.11, row 53 of the table of boxes (reach: „Bereinigen: Metadaten“ while saving): the file with an MPEG-7 Binary box as
    /// the image of a page, saved with the metadata removed — the box is gone from the image.
    /// </summary>
    [Fact]
    public void F12_M11_SavedWithMetadataRemoved_Mpeg7BinaryBoxGone()
    {
        using var saved = F10Saved(F10PdfWithJpx(F12WithMetadataBox("mp7b"), 2, 1), F10Options("save", CleanupItems.Metadata));
        Assert.Equal(-1, saved.GetRawStreamData(F10Image(saved)).AsSpan().IndexOf("Musterfrau"u8));
    }
}
