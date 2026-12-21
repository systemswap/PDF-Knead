using System.IO.Compression;
using System.Text;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Filters.Jpeg;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Rendering;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// Data that are damaged and only partly readable when a copy is written (docs/FEHLERGEDAECHTNIS.md, No. 1446): where the data may stay as
/// stored they stay — written anew they would keep only what could be read; where the copy has to write them anew (a PDF/A copy, a redaction,
/// cutting away hidden parts of images) it writes what could be read, as the display shows it, and says so
/// (<see cref="PdfSaveResult.DamagedDataRewritten"/>). The display says a damaged JPEG and a damaged inline image as it says a damaged stream.
/// </summary>
public sealed class DamagedDataTests
{
    private const string DamagedNotice = "Mindestens ein Datenstrom ist beschädigt und nur teilweise lesbar.";

    /// <summary>Grey samples with some texture, so that a JPEG of them has scan data worth cutting.</summary>
    private static byte[] Grey(int size)
    {
        var samples = new byte[size * size];
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++) samples[y * size + x] = (byte)((x * 7 + y * 13 + x * y / 9) % 256);
        return samples;
    }

    /// <summary>A grey JPEG of <paramref name="size"/> pixels square, and the same cut off two thirds in, in its scan data, without EOI.</summary>
    private static (byte[] Whole, byte[] Cut) Jpeg(int size)
    {
        var whole = SkiaImageCodec.Instance.EncodeJpeg(size, size, 1, Grey(size), 90)!;
        return (whole, whole[..(whole.Length * 2 / 3)]);
    }

    /// <summary>A page of 200 × 200 points drawing the image object 5 with <paramref name="place"/>.</summary>
    private static byte[] PageWithImage(string imageDict, byte[] data, string place = "q 100 0 0 100 50 50 cm /Im0 Do Q")
    {
        return DocumentStructureNormTests.FileOf(
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {place.Length} >>\nstream\n{place}\nendstream",
            $"<< /Type /XObject /Subtype /Image {imageDict} /Length {data.Length} >>\nstream\n{Encoding.Latin1.GetString(data)}\nendstream");
    }

    private static (byte[] File, PdfSaveResult Result) Write(byte[] file, PdfSaveOptions options, Func<IReadOnlyList<PageItem>, IReadOnlyList<PageItem>>? items = null)
    {
        using var doc = PdfDocument.Open(file);
        using var output = new MemoryStream();
        var pages = PageItem.From(doc);
        var result = PdfWriter.Write(doc, items?.Invoke(pages) ?? pages, output, options);
        return (output.ToArray(), result);
    }

    private static PdfStream ImageOf(PdfDocument doc) =>
        Assert.IsType<PdfStream>(doc.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!.Get(PdfName.Get("Im0")));

    /// <summary>Grey samples packed with Flate, whole and with the second half of the packed data gone.</summary>
    private static (byte[] Whole, byte[] Cut) Flate(int size)
    {
        using var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true)) z.Write(Grey(size));
        var whole = packed.ToArray();
        return (whole, whole[..(whole.Length / 2)]);
    }

    [Fact]
    public void Compressing_KeepsADamagedJpegAsStored_AndPacksAWholeOneAnew()
    {
        var (whole, cut) = Jpeg(400);
        Assert.True(JpegDecoder.Decode(cut).Damaged);
        Assert.False(JpegDecoder.Decode(whole).Damaged);
        const string dict = "/Width 400 /Height 400 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /DCTDecode";
        var options = new PdfSaveOptions { Compression = CompressionSettings.For(CompressionPreset.EBook), ImageCodec = SkiaImageCodec.Instance };
        // the whole one at about 290 dpi goes down to 150 dpi: packed anew
        var (wholeCopy, _) = Write(PageWithImage(dict, whole), options);
        using (var doc = PdfDocument.Open(wholeCopy)) Assert.NotEqual(whole, doc.GetRawStreamData(ImageOf(doc)));
        // the damaged one stays as it was: packed anew, the copy would hold only the readable part with the rest grey
        var (cutCopy, result) = Write(PageWithImage(dict, cut), options);
        using (var doc = PdfDocument.Open(cutCopy)) Assert.Equal(cut, doc.GetRawStreamData(ImageOf(doc)));
        Assert.Equal(0, result.DamagedDataRewritten);
    }

    [Fact]
    public void PdfACopy_UnpacksADamagedLzwImage_AndSaysIt()
    {
        // (literal codes of 9 bits: short enough that the table does not reach 10 bits)
        var whole = PdfARuleCases.Lzw(Grey(8));
        // a code beyond the table in the middle: the rest cannot be read
        var damaged = (byte[])whole.Clone();
        for (var i = damaged.Length / 2; i < damaged.Length / 2 + 8; i++) damaged[i] = 0xFF;
        const string dict = "/Width 8 /Height 8 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /LZWDecode";
        var lzw = new PdfDictionary();
        lzw.Set(PdfName.Filter, PdfName.Get("LZWDecode"));
        Assert.True(StreamFilters.Decode(damaged, lzw).Truncated);
        Assert.False(StreamFilters.Decode(whole, lzw).Truncated);
        var options = new PdfSaveOptions { PdfA = PdfAConformance.A2b };
        Assert.Equal(0, Write(PageWithImage(dict, whole), options).Result.DamagedDataRewritten);
        var (copy, result) = Write(PageWithImage(dict, damaged), options);
        Assert.Equal(1, result.DamagedDataRewritten);
        // LZW is not allowed in PDF/A: the image is unpacked as far as it can be read
        using var doc = PdfDocument.Open(copy);
        Assert.NotEqual("LZWDecode", ImageOf(doc).Dictionary.GetName(PdfName.Filter)?.Value);
    }

    [Fact]
    public void Redacting_ADamagedImage_SaysThatThePageHoldsOnlyWhatCouldBeRead()
    {
        var (whole, cut) = Flate(40);
        const string dict = "/Width 40 /Height 40 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode";
        var options = new PdfSaveOptions { ApplyRedactions = true };
        IReadOnlyList<PageItem> Bar(IReadOnlyList<PageItem> pages) =>
            [pages[0].WithElements([new RedactionElement { Rect = new PdfRectangle(60, 60, 90, 90) }])];
        Assert.Equal(0, Write(PageWithImage(dict, whole), options, Bar).Result.DamagedDataRewritten);
        Assert.Equal(1, Write(PageWithImage(dict, cut), options, Bar).Result.DamagedDataRewritten);
    }

    /// <summary>
    /// „Verdeckte Teile von Bildern“: an intact image half beyond the edge of the page is cut; a damaged one stays as it is and its page is
    /// listed among those whose images kept their hidden parts — nothing is written from its damaged data (docs/FEHLERGEDAECHTNIS.md,
    /// No. 1509).
    /// </summary>
    [Fact]
    public void CuttingHiddenImageParts_FromADamagedImage_KeptWholeAndSaid()
    {
        var (whole, cut) = Flate(40);
        const string dict = "/Width 40 /Height 40 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode";
        // half of the image beyond the right edge of the page
        const string place = "q 100 0 0 100 150 50 cm /Im0 Do Q";
        var options = new PdfSaveOptions { Cleanup = CleanupItems.HiddenImageParts, ImageCodec = SkiaImageCodec.Instance };
        var intact = Write(PageWithImage(dict, whole, place), options).Result;
        Assert.Empty(intact.ImagePartsKept);
        Assert.Equal(0, intact.DamagedDataRewritten);
        var (file, damaged) = Write(PageWithImage(dict, cut, place), options);
        Assert.Equal([0], damaged.ImagePartsKept);
        Assert.Equal(0, damaged.DamagedDataRewritten);
        // the image is not cut; its data are those that could be read (a Flate stream cut at its end is packed anew as RFC 1950 asks,
        // nothing of it is lost: No. 963)
        using var copy = PdfDocument.Open(file);
        var kept = Assert.IsType<PdfStream>(copy.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!.Get(PdfName.Get("Im0")));
        Assert.Equal(40, kept.Dictionary.GetInteger(PdfName.Get("Width")));
        using var original = PdfDocument.Open(PageWithImage(dict, cut, place));
        var stored = Assert.IsType<PdfStream>(original.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!.Get(PdfName.Get("Im0")));
        Assert.Equal(original.DecodeStream(stored).Data, copy.DecodeStream(kept).Data);
    }

    [Fact]
    public void Display_SaysADamagedJpeg_AndADamagedInlineImage()
    {
        var (whole, cut) = Jpeg(64);
        const string dict = "/Width 64 /Height 64 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /DCTDecode";
        using (var doc = PdfDocument.Open(PageWithImage(dict, whole)))
        {
            Assert.NotNull(PdfImageDecoder.Decode(new ImageSource(ImageOf(doc), null, null, false, 0), doc));
            Assert.DoesNotContain(DamagedNotice, doc.Problems);
        }
        using (var doc = PdfDocument.Open(PageWithImage(dict, cut)))
        {
            Assert.NotNull(PdfImageDecoder.Decode(new ImageSource(ImageOf(doc), null, null, false, 0), doc));
            Assert.Contains(DamagedNotice, doc.Problems);
        }
        // an inline image of 2 × 2 grey samples in hexadecimal digits with a character that is no digit
        using (var doc = PdfDocument.Open(PageWithImage(dict, whole)))
        {
            var inline = new InlineImage(Dict("/W 2 /H 2 /CS /G /BPC 8 /F /AHx"), Encoding.ASCII.GetBytes("00FF FF00>"));
            Assert.NotNull(PdfImageDecoder.Decode(new ImageSource(null, inline, null, false, 0), doc));
            Assert.DoesNotContain(DamagedNotice, doc.Problems);
            var damaged = new InlineImage(Dict("/W 2 /H 2 /CS /G /BPC 8 /F /AHx"), Encoding.ASCII.GetBytes("00FF GF00>"));
            Assert.NotNull(PdfImageDecoder.Decode(new ImageSource(null, damaged, null, false, 0), doc));
            Assert.Contains(DamagedNotice, doc.Problems);
        }
    }

    /// <summary>A dictionary from PDF syntax (the keys and values of an inline image).</summary>
    private static PdfDictionary Dict(string entries)
    {
        using var source = PdfKnead.Core.Pdf.IO.PdfSource.FromBytes(Encoding.ASCII.GetBytes("<<" + entries + ">>"));
        return (PdfDictionary)new PdfKnead.Core.Pdf.Parsing.PdfParser(new PdfKnead.Core.Pdf.Parsing.PdfLexer(source)).ParseObject();
    }
}
