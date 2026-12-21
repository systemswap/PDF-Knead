using PdfKnead.Core.Pdf.Filters.Jpx;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list f13: ITU-T T.801, M.11.5, M.11.5.1, M.11.6 and M.11.11 — a JPX file without a JP2 Header box, the bit depth
/// of the Image Header box, Codestream Header boxes and fragment tables, Association boxes — written from the sentences of the standard
/// (helpers in M2Tests.f10.cs).
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// ITU-T T.801, M.11.5, sentences 2–4, 6, 7 (reader, counter-case): a JPX file need not have a JP2 Header box; the colour of its first
    /// compositing layer then comes from the Compositing Layer Header box, its Image Header box from the Codestream Header box (M.11.6). A file
    /// without a JP2 Header box whose Colour Group box names CMY is read with that colour: each sample as 255 less its value.
    /// </summary>
    [Fact]
    public void F13_M115_WithoutHeaderBox_ColourOfTheFirstCompositingLayer()
    {
        var cs = JpxTests.AnnexG.Lossless8(2, 1, [10, 200], [20, 100], [30, 50]);
        var image = F10Decode(F10JpxFile(F10Box("jpch", F10IhdrOf(cs)), F10Box("jplh", F10Box("cgrp", F10Enumerated(11, 1))), F10Box("jp2c", cs)));
        Assert.False(image.Truncated);
        Assert.Equal(new byte[] { 245, 235, 225, 55, 155, 205 }, image.Samples);
    }

    /// <summary>
    /// ITU-T T.801, M.11.5.1, sentences 4, 5, 21–26 (writer, case): the bit depth BPC of the Image Header box is that of the decoded
    /// components, after a non-linearity. A codestream of 8-bit components whose NLT of the main header makes them 12 bits is framed with
    /// BPC 11 (12 bits) in its Image Header box.
    /// </summary>
    [Fact]
    public void F13_M1151_FramedCodestreamWithDepthChangingNonLinearity_BpcAfterTheTransformation()
    {
        var cs = F10Codestream(2, 1, [F10Level(10, 200)], rsiz: 0x8200, main: [F10NltLinear(65535, 12)]);
        Assert.Equal(12, JpxCodestream.Parse(cs, 0, cs.Length).Output[0].Precision);
        var file = PdfAJpeg2000.Wrap(cs);
        Assert.NotNull(file);
        Assert.Equal(11, F10HeaderOf(file).Bpc);
    }

    /// <summary>
    /// ITU-T T.801, M.11.6, sentences 2, 5, 6, 9 (a foreign part): a file with several codestreams has one Codestream Header box for each, in
    /// their order. A file with two Contiguous Codestream boxes and one Codestream Header box (palette and mapping) is read with that header
    /// for the first codestream — the colours of the palette —, and the deviation counts as damage.
    /// </summary>
    [Fact]
    public void F13_M116_TwoCodestreamsOneCodestreamHeader_FirstReadAndReported()
    {
        var first = JpxTests.AnnexG.Lossless8(2, 1, [0, 1]);
        var second = JpxTests.AnnexG.Lossless8(2, 1, [1, 0]);
        var image = F10Decode(F10JpxFile(F10Box("jp2h", F10IhdrOf(first), F10Enumerated(16, 1)),
            F10Box("jpch", F10Pclr([10, 20, 30], [40, 50, 60]), F10Cmap((0, 1, 0), (0, 1, 1), (0, 1, 2))), F10Box("jp2c", first), F10Box("jp2c", second)));
        Assert.Equal(3, image.Channels);
        Assert.Equal(new byte[] { 10, 20, 30, 40, 50, 60 }, image.Samples);
        Assert.True(image.Truncated);
    }

    /// <summary>
    /// A document whose image is a JPX file with a Fragment Table box for codestream 0 (4 × 3 pixels, its fragment in a Media Data box at the
    /// end) in front of a Contiguous Codestream box of 2 × 1 pixels, the image dictionary with /Width 4 and /Height 3.
    /// </summary>
    private static byte[] F13FragmentTableFirst()
    {
        var zero = JpxTests.AnnexG.Lossless8(4, 3, [.. Enumerable.Range(0, 12).Select(i => i * 20)]);
        var other = JpxTests.AnnexG.Lossless8(2, 1, [10, 200]);
        byte[] Build(long offset) =>
        [
            .. F10Signature, .. F10FileType("jpx ", "jpx "), .. F10Box("jp2h", F10IhdrOf(zero), F10Enumerated(17, 1)),
            .. F10Box("ftbl", F10Box("flst", F10U16(1), F10U32(offset >> 32), F10U32(offset), F10U32(zero.Length), F10U16(0))),
            .. F10Box("jp2c", other), .. F10Box("mdat", zero),
        ];
        var layout = Build(0);
        var file = Build(F10Boxes(layout, 0, layout.Length).Single(b => b.Type == "mdat").Start);
        var image = F10Decode(file);
        Assert.Equal((4, 3), (image.Width, image.Height));
        return F10PdfWithJpx(file, 4, 3);
    }

    /// <summary>
    /// ITU-T T.801, M.11.6, sentences 7, 8 (writer, case): a Fragment Table box stands for a codestream as a Contiguous Codestream box does,
    /// in the order of the file. A document whose JPX image holds codestream 0 (4 × 3) in fragments listed before a Contiguous Codestream box of
    /// 2 × 1 keeps /Width 4 and /Height 3 when it is saved.
    /// </summary>
    [Fact]
    public void F13_M116_FragmentTableBeforeAnotherCodestream_SavedWithTheSizeOfCodestream0()
    {
        using var saved = F10Saved(F13FragmentTableFirst(), F10Options("save"));
        var image = F10Image(saved).Dictionary;
        Assert.Equal(((long?)4, (long?)3), (image.GetInteger(PdfName.Get("Width")), image.GetInteger(PdfName.Get("Height"))));
    }

    /// <summary>
    /// ITU-T T.801, M.11.6, sentences 7, 8 (reach: saving as another version and flattening, which write images through the same writer as
    /// saving, pages and merging, compressing): the same document keeps /Width 4 and /Height 3.
    /// </summary>
    [Theory]
    [InlineData("version 2.0")]
    [InlineData("flatten")]
    public void F13_M116_FragmentTableBeforeAnotherCodestream_OtherWritingWays_SizeOfCodestream0(string way)
    {
        using var saved = F10Saved(F13FragmentTableFirst(), F10Options(way));
        var image = F10Image(saved).Dictionary;
        Assert.Equal(((long?)4, (long?)3), (image.GetInteger(PdfName.Get("Width")), image.GetInteger(PdfName.Get("Height"))));
    }

    /// <summary>
    /// The JPX file of the Association boxes of M.11.11: with <paramref name="associations"/> an Association box (label and XML) in front of the
    /// Reader Requirements box and an Association box of only one box (XML) before the codestream; the requirements name feature 7.
    /// </summary>
    private static byte[] F13WithAssociations(byte[] cs, bool associations)
    {
        var boxes = new List<byte[]>();
        if (associations) boxes.Add(F10Box("asoc", F10Box("lbl ", F10Ascii("Bild")), F10Box("xml ", F10Ascii("<notiz>Max Mustermann</notiz>"))));
        boxes.Add(F10Rreq(7));
        boxes.Add(F10Box("jp2h", F10IhdrOf(cs), F10Enumerated(17, 1)));
        if (associations) boxes.Add(F10Box("asoc", F10Box("xml ", F10Ascii("<notiz>allein</notiz>"))));
        boxes.Add(F10Box("jp2c", cs));
        return F10JpxFile([.. boxes]);
    }

    /// <summary>
    /// ITU-T T.801, M.11.11, sentences 8–10, 24–26, 36–38 (a foreign part): an Association box holds at least two boxes, and the Reader
    /// Requirements box follows the File Type box. A file with an Association box in front of the Reader Requirements box and one with a
    /// single box shows the same image as without them, and its Reader Requirements are evaluated (feature 7 missing); after „Bereinigen:
    /// Metadaten“ the same.
    /// </summary>
    [Fact]
    public void F13_M1111_AssociationBeforeTheRequirementsAndWithOneBox_SameImageRequirementsEvaluated()
    {
        var cs = JpxTests.AnnexG.Lossless8(2, 1, [10, 200]);
        var plain = F10Decode(F13WithAssociations(cs, false));
        Assert.Equal([7], plain.MissingFeatures);
        var file = F13WithAssociations(cs, true);
        var cleaned = ObjectMetadata.Jpx(file);
        Assert.NotNull(cleaned);
        foreach (var data in new[] { file, cleaned })
        {
            var image = F10Decode(data);
            Assert.Equal(plain.Samples, image.Samples);
            Assert.Equal([7], image.MissingFeatures);
        }
    }
}
