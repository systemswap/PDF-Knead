using System.Text;
using System.Text.RegularExpressions;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, the findings of the readers of part c (ITU-T T.4, T.6; ISO 32000-2, 7.4.6): data that break the code rules
/// where the rows still have one reading are read on and reported as damaged (S-A A325), more two-dimensional rows than /K − 1 are read as
/// their tag bits say (S-A A324), and the PDF/A copy unpacks fax data behind a filter PDF/A does not allow inline. Rows of 8 pixels are
/// written as bits from the code tables of ITU-T T.4 (Tables 2, 3a, 3b and 4); black = 0 with the default /BlackIs1 false. Helpers have
/// the prefix Cb.
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// Reads the bits through the filter with the given parameters (/Columns 8 unless given); <paramref name="sizeHint"/> as for an image.
    /// </summary>
    private static StreamFilters.DecodeResult CbRead(string bits, int sizeHint, params (string Key, PdfObject Value)[] parms) =>
        StreamFilters.Decode(C1Pack(bits), C1Filter(parms), sizeHint);

    /// <summary>One row of 8 pixels from its bits, most significant first; 1 = white with /BlackIs1 false.</summary>
    private static byte CbRow(string pixels) => Convert.ToByte(pixels, 2);

    /// <summary>
    /// ITU-T T.4, 4.1.1 (side Fremdes): the runs of a row add up to its width. A one-dimensional row of 8 pixels with white 2 and black 8 runs
    /// two pixels beyond it: the row is read up to its end (white 2, black 6) and the data reported as damaged; the same row with black 6 is
    /// whole.
    /// </summary>
    [Fact]
    public void Cb_OneDimensional_RunBeyondTheRow_CutAtItsEnd_Damaged()
    {
        var beyond = CbRead("0111" + "000101", 1, ("K", PdfInteger.Of(0)), ("Rows", PdfInteger.Of(1)));
        Assert.Equal([CbRow("11000000")], beyond.Data);
        Assert.True(beyond.Truncated);

        var whole = CbRead("0111" + "0010", 1, ("K", PdfInteger.Of(0)), ("Rows", PdfInteger.Of(1)));
        Assert.Equal([CbRow("11000000")], whole.Data);
        Assert.False(whole.Truncated);
    }

    /// <summary>
    /// ITU-T T.4, 4.2.1.3.2 and T.6, 2.2.3 (side Fremdes): the changing elements of a two-dimensional row lie within it. Horizontal mode with
    /// white 2 and black 8 over a white row, and vertical mode VR3 below a black element at 7 (a1 at 10), run beyond the row of 8: read up to
    /// its end, damaged.
    /// </summary>
    [Fact]
    public void Cb_TwoDimensional_ChangingElementBeyondTheRow_CutAtItsEnd_Damaged()
    {
        var horizontal = CbRead("001" + "0111" + "000101" + C1Eol + C1Eol, 1, ("K", PdfInteger.Of(-1)));
        Assert.Equal([CbRow("11000000")], horizontal.Data);
        Assert.True(horizontal.Truncated);

        // row 1: white 7, black 1 (horizontal mode up to the end of the row); row 2: VR3 from b1 = 7
        var row1 = "001" + "1111" + "010";
        var vertical = CbRead(row1 + "0000011" + C1Eol + C1Eol, 2, ("K", PdfInteger.Of(-1)));
        Assert.Equal([CbRow("11111110"), CbRow("11111111")], vertical.Data);
        Assert.True(vertical.Truncated);

        var whole = CbRead(row1 + row1 + C1Eol + C1Eol, 2, ("K", PdfInteger.Of(-1)));
        Assert.Equal([CbRow("11111110"), CbRow("11111110")], whole.Data);
        Assert.False(whole.Truncated);
    }

    /// <summary>
    /// ITU-T T.4, 4.2.1.3.1 (side Fremdes): a1 is the next changing element to the right of a0. Horizontal mode white 2, black 3 leaves a0 at
    /// 5; VL3 from b1 = 8 (a white reference row) puts a1 at 5, on a0: taken at a0 — the black run goes on, V0 ends it at the end of the
    /// row — and damaged.
    /// </summary>
    [Fact]
    public void Cb_Vertical_A1OnA0_TakenAtA0_Damaged()
    {
        var read = CbRead("001" + "0111" + "10" + "0000010" + "1" + C1Eol + C1Eol, 1, ("K", PdfInteger.Of(-1)));
        Assert.Equal([CbRow("11000000")], read.Data);
        Assert.True(read.Truncated);
    }

    /// <summary>
    /// ITU-T T.4, 4.1.1 and the note to Table 3b (side Fremdes): a make-up code is followed by the terminating code — by another make-up code
    /// only after 2 560. White 64 + 64 + 0 and black 64 + 8 on a row of 200: read as the sum (white 128, black 72), damaged. White
    /// 2 560 + 2 560 + 64 + 16 on a row of 5 200 is whole.
    /// </summary>
    [Fact]
    public void Cb_MakeUpCodeAfterAMakeUpCodeBelow2560_AddedUp_Damaged()
    {
        var twice = CbRead("11011" + "11011" + "00110101" + "0000001111" + "000101", 25,
            ("K", PdfInteger.Of(0)), ("Columns", PdfInteger.Of(200)), ("Rows", PdfInteger.Of(1)));
        Assert.Equal([.. Enumerable.Repeat((byte)0xFF, 16), .. Enumerable.Repeat((byte)0x00, 9)], twice.Data);
        Assert.True(twice.Truncated);

        var long2560 = CbRead("000000011111" + "000000011111" + "11011" + "101010", 650,
            ("K", PdfInteger.Of(0)), ("Columns", PdfInteger.Of(5200)), ("Rows", PdfInteger.Of(1)));
        Assert.Equal(Enumerable.Repeat((byte)0xFF, 650), long2560.Data);
        Assert.False(long2560.Truncated);
    }

    /// <summary>
    /// ITU-T T.4, 4.2.2 (side Fremdes): the first row of a page is coded one-dimensionally (EOL + 1 before it). /K 2 without EOLs, the first
    /// row with tag 0 and two-dimensional codes: read against a white row, damaged; with tag 1 and the same pixels one-dimensionally, whole.
    /// </summary>
    [Fact]
    public void Cb_FirstRowTwoDimensional_ReadAgainstWhite_Damaged()
    {
        var twoD = CbRead("0" + C1Row2DFirst, 1, ("K", PdfInteger.Of(2)), ("Rows", PdfInteger.Of(1)));
        Assert.Equal([C1Row], twoD.Data);
        Assert.True(twoD.Truncated);

        var oneD = CbRead("1" + C1Row1D, 1, ("K", PdfInteger.Of(2)), ("Rows", PdfInteger.Of(1)));
        Assert.Equal([C1Row], oneD.Data);
        Assert.False(oneD.Truncated);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.6, Table 11 (EndOfBlock), and ITU-T T.4, 4.1.4, T.6, 2.4 (side Fremdes): data without RTC or EOFB that end before the
    /// rows of the image — as an image of 3 rows, with /Rows 3 and EndOfBlock true or false, and Group 3 with zeros up to the end — keep the
    /// rows decoded, white below, and are damaged; the same data with all 3 rows, or ended by EOFB, are whole.
    /// </summary>
    [Fact]
    public void Cb_DataEndWithoutEndMarkBeforeTheRows_WhiteBelow_Damaged()
    {
        var two = C1Row2DFirst + C1Row2DSame;
        byte white = 0xFF;

        var image = CbRead(two, 3, ("K", PdfInteger.Of(-1)));
        Assert.Equal([C1Row, C1Row, white], image.Data);
        Assert.True(image.Truncated);

        var rows = CbRead(two, 0, ("K", PdfInteger.Of(-1)), ("Rows", PdfInteger.Of(3)));
        Assert.Equal([C1Row, C1Row], rows.Data[..2]);
        Assert.True(rows.Truncated);

        var noEndOfBlock = CbRead(two, 0, ("K", PdfInteger.Of(-1)), ("Rows", PdfInteger.Of(3)), ("EndOfBlock", PdfBoolean.False));
        Assert.Equal([C1Row, C1Row, white], noEndOfBlock.Data);
        Assert.True(noEndOfBlock.Truncated);

        var zeros = CbRead(C1Eol + C1Row1D + C1Eol + C1Row1D + "0000000000000000", 3, ("K", PdfInteger.Of(0)));
        Assert.Equal([C1Row, C1Row, white], zeros.Data);
        Assert.True(zeros.Truncated);

        Assert.False(CbRead(two + C1Row2DSame, 3, ("K", PdfInteger.Of(-1))).Truncated);
        Assert.False(CbRead(two + C1Row2DSame, 0, ("K", PdfInteger.Of(-1)), ("Rows", PdfInteger.Of(3))).Truncated);
        var ended = CbRead(two + C1Eol + C1Eol, 3, ("K", PdfInteger.Of(-1)));
        Assert.Equal([C1Row, C1Row, white], ended.Data);
        Assert.False(ended.Truncated);
    }

    /// <summary>
    /// ITU-T T.4, 4.2.1.1 sentence 2 and ISO 32000-2, 7.4.6 (side Fremdes): with /K &gt; 0 a one-dimensional row is followed by at most K − 1
    /// two-dimensional ones; PDF-Knead reads every row as its tag bit says (S-A A324). /K 1 — no two-dimensional row allowed — with the
    /// second and third row tagged two-dimensional: all three rows read, without a report.
    /// </summary>
    [Fact]
    public void Cb_MoreTwoDimensionalRowsThanKMinus1_ReadAsTheTagBitSays_Undamaged()
    {
        var read = CbRead(C1Eol + "1" + C1Row1D + C1Eol + "0" + C1Row2DSame + C1Eol + "0" + C1Row2DSame, 3,
            ("K", PdfInteger.Of(1)), ("EndOfLine", PdfBoolean.True));
        Assert.Equal([C1Row, C1Row, C1Row], read.Data);
        Assert.False(read.Truncated);
    }

    /// <summary>
    /// ISO 19005-2, 6.1.10 (side Schreiben): the PDF/A copy unpacks an inline image whose filters PDF/A does not allow inline (LZW in front
    /// of CCITTFaxDecode) to its samples — the fax filter is unpacked with the other one, it does not stay as an image filter — and packs
    /// them with Flate. Fax data with an extension code ITU-T T.4, Table 4 does not define go in as far as they can be read, and the result
    /// of the copy says so, once; whole data do not. The content as read is not written beside the one written anew.
    /// </summary>
    [Fact]
    public void Cb_PdfACopy_InlineFaxImageBehindLzw_UnpackedOnceAndTheDamageSaidOnce()
    {
        var whole = C1Pack(C1Row2DFirst + C1Row2DSame + C1Eol + C1Eol);
        var damaged = C1Pack(C1Row2DFirst + "0000001000" + C1Eol + C1Eol);
        var faxOnly = C1Filter(("K", PdfInteger.Of(-1)), ("Rows", PdfInteger.Of(2)));
        Assert.False(StreamFilters.Decode(whole, faxOnly).Truncated);
        Assert.True(StreamFilters.Decode(damaged, faxOnly).Truncated);
        foreach (var (fax, damage) in new[] { (whole, 0), (damaged, 1) })
        {
            var lzw = PdfARuleCases.Lzw(fax);
            var content = "q 80 0 0 20 10 10 cm BI /W 8 /H 2 /IM true /F [/LZW /CCF] /DP [null << /K -1 /Columns 8 /Rows 2 >>] ID " +
                Encoding.Latin1.GetString(lzw) + " EI Q";
            var file = DocumentStructureNormTests.FileOf(
                "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R >>",
                $"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
            using var doc = PdfDocument.Open(file);
            using var output = new MemoryStream();
            var result = PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions { PdfA = PdfAConformance.A2b });
            Assert.Equal(damage, result.DamagedDataRewritten);

            using var copy = PdfDocument.Open(output.ToArray());
            var page = Assert.IsType<PdfStream>(copy.Pages[0].Dictionary.Get(PdfName.Contents));
            var text = Encoding.Latin1.GetString(copy.DecodeStream(page).Data);
            Assert.Contains("BI", text);
            Assert.DoesNotContain("/CCF", text);
            Assert.DoesNotContain("/LZW", text);
            Assert.Contains("/Fl", text);
            // the content as read is not written beside the one written anew (docs/FEHLERGEDAECHTNIS.md, No. 1482)
            Assert.Single(copy.ObjectNumbers, n => copy.GetObject(n) is PdfStream s && s.Dictionary.Get(PdfName.Subtype) is PdfNull &&
                Regex.IsMatch(Encoding.Latin1.GetString(copy.DecodeStream(s).Data), @"(^|\s)BI\s*/W"));
        }
    }

    /// <summary>
    /// ISO 32000-2, 7.4.6, sentence 15 (side Fremdes): the filter neither corrects errors nor sets up anew beyond /DamagedRowsBeforeError,
    /// so the rows of a fax image whose data break off are no source to write it anew. Compressing with JBIG2 repacks a whole Group 4 image
    /// and leaves a damaged one byte for byte as it is; cutting off a hidden part cuts a whole image to the part and leaves a damaged one
    /// uncut.
    /// </summary>
    [Fact]
    public void Cb_DamagedFaxImage_NeitherRepackedNorCut_WholeOneIs()
    {
        const int w = 1200, h = 900, rowBytes = w / 8;
        var bits = new byte[rowBytes * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                if ((y % 40) < 28 && (x % 90) < 70 && ((x / 3 + y / 4) % 5 == 0 || y % 40 == 27)) continue;   // black: lines of a text page
                else bits[y * rowBytes + x / 8] |= (byte)(0x80 >> (x & 7));
        var whole = CcittEncoder.EncodeG4(bits, w, h, rowBytes, blackIs1: false);
        var damaged = (byte[])whole.Clone();
        Array.Clear(damaged, damaged.Length / 2, 8);   // 64 zero bits in the middle: no code of ITU-T T.6 is that long
        var parms = TestPdf.Dict(("K", PdfInteger.Of(-1)), ("Columns", PdfInteger.Of(w)), ("Rows", PdfInteger.Of(h)));
        var dict = TestPdf.Dict(("Filter", TestPdf.N("CCITTFaxDecode")), ("DecodeParms", parms));
        Assert.False(StreamFilters.Decode(whole, dict, rowBytes * h).Truncated);
        Assert.True(StreamFilters.Decode(damaged, dict, rowBytes * h).Truncated);

        foreach (var (data, isWhole) in new[] { (whole, true), (damaged, false) })
        {
            var pdf = TestPdf.Simple(1, null);
            var image = pdf.Add(new PdfStream(TestPdf.Dict(("Type", TestPdf.N("XObject")), ("Subtype", TestPdf.N("Image")), ("Width", PdfInteger.Of(w)),
                ("Height", PdfInteger.Of(h)), ("ColorSpace", TestPdf.N("DeviceGray")), ("BitsPerComponent", PdfInteger.Of(1)),
                ("Filter", TestPdf.N("CCITTFaxDecode")), ("DecodeParms", parms)), data));
            var content = pdf.Add(TestPdf.FlateStream(Encoding.ASCII.GetBytes("q 480 0 0 360 72 100 cm /Im0 Do Q")));
            var page = (PdfDictionary)pdf.Get(5);
            page.Set(PdfName.Contents, TestPdf.Ref(content));
            page.Set(PdfName.Resources, TestPdf.Dict(("XObject", TestPdf.Dict(("Im0", TestPdf.Ref(image))))));
            using var original = PdfDocument.Open(pdf.Build());

            using var output = new MemoryStream();
            PdfWriter.Write(original, PageItem.From(original), output, new PdfSaveOptions
                { Compression = CompressionSettings.For(CompressionPreset.Lossless) with { BilevelCodec = BilevelMethod.Jbig2 } });
            using var compressed = PdfDocument.Open(output.ToArray());
            var written = (PdfStream)compressed.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!.Get(PdfName.Get("Im0"))!;
            Assert.Equal(isWhole ? "JBIG2Decode" : "CCITTFaxDecode", written.Dictionary.GetName(PdfName.Filter)?.Value);
            if (!isWhole) Assert.Equal(data, compressed.GetRawStreamData(written));

            var cut = ImageCut.Cut(original, (PdfStream)original.GetObject(image)!, null, 0, 0, 0.5, 1);
            if (isWhole) Assert.Equal(w / 2, cut?.Dictionary.GetInteger(PdfName.Get("Width")));
            else Assert.Null(cut);
        }
    }
}
