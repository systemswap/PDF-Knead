using System.Text;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters.Jpx;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

// M2, ITU-T T.800, I.4, I.7 and I.8 (package f9): box lengths, the vendor boxes and unknown boxes of a JP2 file — read by the decoder, walked by
// the metadata cleaner, the PDF/A check and the writer; each test is written from the sentences it names, with the files of package f2.
public sealed partial class M2NormTests
{
    /// <summary>A box with a damaged length behind the codestream: LBox 3 (reserved), XLBox 8 (below 16), or a length beyond the end of the file.</summary>
    private static byte[] F9Damaged(string kind) => kind switch
    {
        "lbox3" => [0, 0, 0, 3, (byte)'a', (byte)'b', (byte)'c', (byte)'d', 1, 2, 3, 4],
        "xlbox8" => [0, 0, 0, 1, (byte)'a', (byte)'b', (byte)'c', (byte)'d', 0, 0, 0, 0, 0, 0, 0, 8, 1, 2, 3, 4],
        _ => [0, 0, 0x10, 0, (byte)'a', (byte)'b', (byte)'c', (byte)'d', 1, 2, 3, 4],
    };

    private static byte[] F9Xml => F2Box("xml ", Encoding.ASCII.GetBytes("<a>Max Mustermann</a>"));

    /// <summary>The three vendor boxes of ITU-T T.800, I.7: XML, UUID, UUID info (with a UUID list and a data entry URL).</summary>
    private static byte[] F9Vendor(string type)
    {
        byte[] uuid = [.. Enumerable.Range(1, 16).Select(i => (byte)(i * 13))];
        return type switch
        {
            "xml " => F9Xml,
            "uuid" => F2Box("uuid", uuid, [1, 2, 3]),
            _ => F2Box("uinf", F2Box("ulst", F2Be16(1), uuid), F2Box("url ", [0, 0, 0, 0], "x\0"u8.ToArray())),
        };
    }

    /// <summary>
    /// ITU-T T.800, I.4, sentences 7–11 and 20–23: LBox 0 means the box reaches to the end of the file; a box inside a superbox that ends with
    /// it is to be read to the end of that superbox. A colour specification box with LBox 0 as the last box of a JP2 header box of its own
    /// length reaches to the end of the header box: the image and its colour are those of the file with the explicit length.
    /// </summary>
    [Fact]
    public void F9_InnerBoxOfLengthZero_ReachesToTheEndOfItsSuperbox()
    {
        var codestream = F2Codestream(new F2Image());
        byte[] colr = [0, 0, 0, 0, (byte)'c', (byte)'o', (byte)'l', (byte)'r', 1, 0, 0, .. F2Be32(16)];
        byte[] inner = [.. F2Start, .. F2Box("jp2h", F2Ihdr(8, 4, 3), colr), .. F2Box("jp2c", codestream)];
        var expected = JpxDecoder.Decode(F2Jp2(codestream), long.MaxValue);
        var read = JpxDecoder.Decode(inner, long.MaxValue);
        Assert.Equal(expected.Color, read.Color);
        Assert.Equal(expected.Samples, read.Samples);
    }

    /// <summary>
    /// ITU-T T.800, I.4, sentences 7–12, 20–23, 27 and the table of XLBox (on the path „Bereinigen“): a box behind the codestream with a reserved
    /// length (LBox 3), an XLBox below 16 or a length beyond the end of the file does not keep the metadata cleaner from the XML box before the
    /// codestream: the XML box goes, the damaged box stays as it is.
    /// </summary>
    [Theory]
    [InlineData("lbox3")]
    [InlineData("xlbox8")]
    [InlineData("beyondEnd")]
    public void F9_MetadataRemoved_DamagedBoxBehindTheCodestream_XmlGone(string damage)
    {
        var codestream = F2Codestream(new F2Image());
        var with = F2Jp2(codestream, before: [F9Xml], after: [F9Damaged(damage)]);
        Assert.Equal(F2Jp2(codestream, after: [F9Damaged(damage)]), ObjectMetadata.Jpx(with));
    }

    /// <summary>
    /// ITU-T T.800, I.4, sentence 12 (on the path „Bereinigen“ of a document): the image of a page with an XML box and a box of LBox 3 behind
    /// the codestream, saved with „Metadaten entfernen“, keeps its data without the XML box.
    /// </summary>
    [Fact]
    public void F9_Cleanup_ReservedLengthBehindTheCodestream_XmlGone()
    {
        var codestream = F2Codestream(new F2Image());
        var file = F2PdfWithImage(F2Jp2(codestream, before: [F9Xml], after: [F9Damaged("lbox3")]), ("Width", PdfInteger.Of(8)), ("Height", PdfInteger.Of(4)));
        using var saved = PdfDocument.Open(F2Save(file, new PdfSaveOptions { Cleanup = CleanupItems.Metadata, CompressStreams = false }));
        Assert.Equal(F2Jp2(codestream, after: [F9Damaged("lbox3")]), F2SavedImage(saved).Raw);
    }

    /// <summary>
    /// ITU-T T.800, I.4, sentences 7, 20–23 and 27 (LBox 1: the length in XLBox), and I.8, sentences 1–2 (a reader skips a box it does not know)
    /// — on the paths „Speichern“, „Speichern als andere Fassung“ (2.0), „Seiten und Zusammenführen“ (the pages as a list), „Komprimieren“
    /// (lossless) and „Flachlegen“: an image whose contiguous codestream box stands behind a box with an XLBox and a box of an unknown type,
    /// with /Width and /Height that are not those of the codestream, is written with the size of the codestream; saved as it is, its data stay
    /// as stored.
    /// </summary>
    [Theory]
    [InlineData("save")]
    [InlineData("version")]
    [InlineData("pages")]
    [InlineData("compress")]
    [InlineData("flatten")]
    public void F9_Saved_CodestreamBehindExtendedAndUnknownBoxes_SizeFromTheCodestream(string path)
    {
        byte[] extended = [0, 0, 0, 1, (byte)'a', (byte)'b', (byte)'c', (byte)'d', .. F2Be32(0), .. F2Be32(24), 1, 2, 3, 4, 5, 6, 7, 8];
        var jp2 = F2Jp2(F2Codestream(new F2Image()), before: [extended, F2Box("wxyz", [9, 9, 9])]);
        using var doc = PdfDocument.Open(F2PdfWithImage(jp2, ("Width", PdfInteger.Of(5)), ("Height", PdfInteger.Of(3))));
        using var output = new MemoryStream();
        switch (path)
        {
            case "version":
                PdfWriter.Write(doc, output, new PdfSaveOptions { Version = PdfVersion.V20 });
                break;
            case "pages":
                PdfWriter.Write(doc, [.. PageItem.From(doc), .. PageItem.From(doc)], output, new PdfSaveOptions());
                break;
            case "compress":
                PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions { Compression = CompressionSettings.For(CompressionPreset.Lossless) });
                break;
            case "flatten":
                PdfWriter.Write(doc, output, new PdfSaveOptions { Flatten = true });
                break;
            default:
                PdfWriter.Write(doc, output, new PdfSaveOptions());
                break;
        }
        using var saved = PdfDocument.Open(output.ToArray());
        var image = (PdfStream)saved.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!.Get(PdfName.Get("Im1"))!;
        Assert.Equal(8, image.Dictionary.GetInteger(PdfName.Get("Width")));
        Assert.Equal(4, image.Dictionary.GetInteger(PdfName.Get("Height")));
        if (path == "save") Assert.Equal(jp2, F2SavedImage(saved).Raw);
    }

    /// <summary>
    /// ITU-T T.800, I.4, sentence 12 (on the path PDF/A): a box of LBox 3 behind the codestream does not hide the image header and the colour
    /// specification before it from the PDF/A check — no fault, three colour channels in sRGB, as for the file without that box.
    /// </summary>
    [Fact]
    public void F9_PdfACheck_ReservedLengthBehindTheCodestream_HeaderFound()
    {
        var codestream = F2Codestream(new F2Image());
        var file = F2Jp2(codestream, after: [F9Damaged("lbox3")]);
        Assert.Empty(PdfAJpeg2000.Faults(F2Jp2(codestream), imageColourSpace: false));
        Assert.Empty(PdfAJpeg2000.Faults(file, imageColourSpace: false));
        var colour = JpxDecoder.FileColour(file);
        Assert.NotNull(colour);
        Assert.Equal((3, 16u), (colour.Channels, colour.Spec!.EnumCs));
    }

    /// <summary>
    /// ITU-T T.800, I.4, sentences 27–29 (XLBox from 16 on) with sentence 12 (LBox 2 to 7 reserved): an XLBox of 8 behind the codestream is
    /// reported as damaged like a reserved LBox; the image is that of the file without the box.
    /// </summary>
    [Theory]
    [InlineData("lbox3")]
    [InlineData("xlbox8")]
    public void F9_DamagedLengthBehindTheCodestream_Reported(string damage)
    {
        var codestream = F2Codestream(new F2Image());
        var read = F2Decode(F2Jp2(codestream, after: [F9Damaged(damage)]));
        Assert.NotNull(read);
        Assert.Equal(F2Clean(codestream), read.Value.Planes);
        Assert.True(read.Value.Truncated);
    }

    /// <summary>
    /// ITU-T T.800, I.7.1, sentences 1–2, 5 and 7; I.7.2, sentences 1–2, 13 and 15; I.7.3, sentences 1–6: an XML, UUID or UUID info box may stand
    /// anywhere in the file except before the file type box. Between the signature and the file type box it leaves the file without an image
    /// (refused); right behind the file type box it is passed over and the image is read.
    /// </summary>
    [Theory]
    [InlineData("xml ")]
    [InlineData("uuid")]
    [InlineData("uinf")]
    public void F9_VendorBoxBeforeTheFileType_NoImage(string type)
    {
        var codestream = F2Codestream(new F2Image());
        var jp2 = F2Jp2(codestream);
        var signature = F2Start[..12];
        var rest = jp2[12..];
        var fileType = F2Start[12..];
        Assert.Throws<JpxException>(() => JpxDecoder.DecodePlanes([.. signature, .. F9Vendor(type), .. rest], long.MaxValue));
        Assert.Equal(F2Clean(codestream), F2Clean([.. signature, .. fileType, .. F9Vendor(type), .. jp2[F2Start.Length..]]));
    }
}
