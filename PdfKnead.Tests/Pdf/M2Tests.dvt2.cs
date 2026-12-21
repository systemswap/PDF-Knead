using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Filters.Jbig2;
using PdfKnead.Core.Pdf.Graphics;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, the review of the lines on JBIG2 (ISO 32000-2, 7.4.7; ITU-T T.88 (08/2018), 7.4.8 to 7.4.12 and Annex D): what ends
/// the page of a PDF image and what may follow that end, the file header of a stand-alone file in an image stream, the random-access
/// organisation, the order and the numbers of the segments, and segments of page 0 in the image stream. The streams are built by hand from
/// MMR generic regions (ITU-T T.6) on a page of 16 × 8: the left half and the right half, so that a region drawn or left out shows.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers

    /// <summary>A segment header (ITU-T T.88, 7.2) with a one-byte number, one-byte references, the page association <paramref name="page"/>, and the data.</summary>
    private static byte[] Dv2Segment(int number, int type, int page, byte[] data, params byte[] referred) =>
        [0, 0, 0, (byte)number, (byte)type, (byte)(referred.Length << 5), .. referred, (byte)page, .. D1U32(data.Length), .. data];

    /// <summary>Page information (ITU-T T.88, 7.4.8) as segment <paramref name="number"/> with its page association and flags (7.4.8.5), not striped.</summary>
    private static byte[] Dv2Page(int number, int page = 1, int flags = 0, int width = 16, int height = 8) =>
        Dv2Segment(number, 48, page, [.. D1U32(width), .. D1U32(height), .. new byte[8], (byte)flags, 0, 0]);

    /// <summary>The left half of the page of these tests (8 × 8 at x 0): a diagonal and two edges.</summary>
    private static readonly bool[] Dv2LeftHalf = D1Bitmap(8, 8, (x, y) => x == y || x == 0 || y == 7);

    /// <summary>The right half of the page of these tests (8 × 8 at x 8): slanted lines and the right edge.</summary>
    private static readonly bool[] Dv2RightHalf = D1Bitmap(8, 8, (x, y) => (x + 2 * y) % 5 == 0 || x == 7);

    /// <summary>The immediate MMR generic region (ITU-T T.88, 7.4.6) of the left half at (0, 0), on page <paramref name="page"/>.</summary>
    private static byte[] Dv2Left(int number, int page = 1) =>
        Dv2Segment(number, 38, page, [.. D1RegionInfo(8, 8, 0, 0, 0), 0x01, .. D1Mmr(Dv2LeftHalf, 8, 8)]);

    /// <summary>The immediate MMR generic region of the right half at (8, 0), on page <paramref name="page"/>.</summary>
    private static byte[] Dv2Right(int number, int page = 1) =>
        Dv2Segment(number, 38, page, [.. D1RegionInfo(8, 8, 8, 0, 0), 0x01, .. D1Mmr(Dv2RightHalf, 8, 8)]);

    /// <summary>The picture of the page of 16 × 8 with the left half, the right half, both or neither drawn.</summary>
    private static string Dv2Picture(bool left, bool right) =>
        D1Picture(D1Bitmap(16, 8, (x, y) => x < 8 ? left && Dv2LeftHalf[y * 8 + x] : right && Dv2RightHalf[y * 8 + x - 8]), 16);

    /// <summary>An end of page segment (ITU-T T.88, 7.4.9) with <paramref name="length"/> bytes of data (none is right).</summary>
    private static byte[] Dv2EndOfPage(int number, int page = 1, int length = 0) => Dv2Segment(number, 49, page, new byte[length]);

    /// <summary>An end of file segment (ITU-T T.88, 7.4.11), of no page, without data.</summary>
    private static byte[] Dv2EndOfFile(int number) => Dv2Segment(number, 51, 0, []);

    /// <summary>The segments of a page of both halves: page information 0, left half 1, right half 2.</summary>
    private static byte[][] Dv2BothHalves() => [Dv2Page(0), Dv2Left(1), Dv2Right(2)];

    /// <summary>Decodes data as an image of 16 × 8: the picture, whether it is reported as damaged, and the deviations noted.</summary>
    private static (string Picture, bool Truncated, SortedSet<string> Deviations) Dv2Decode(byte[] data, byte[]? globals = null)
    {
        var (black, truncated, deviations) = D1Decode(data, 16, 8, globals);
        return (D1Picture(black, 16), truncated, deviations);
    }

    /// <summary>
    /// Decodes <paramref name="data"/> as the stream of an image XObject of 16 × 8 (DeviceGray, 1 bit, /JBIG2Decode) on the way the display, print,
    /// export and recognition take (PdfImageDecoder): the picture of its black pixels and whether the document reports a damaged stream.
    /// </summary>
    private static (string Picture, bool Damaged) Dv2InAPdfImage(byte[] data)
    {
        const int width = 16, height = 8;
        var stream = System.Text.Encoding.Latin1.GetString(data);
        using var doc = PdfDocument.Open(DocumentStructureNormTests.FileOf(
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 80 40] /Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>",
            "<< /Length 30 >>\nstream\nq 80 0 0 40 0 0 cm /Im0 Do Q   \nendstream",
            $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceGray /BitsPerComponent 1 /Filter /JBIG2Decode " +
            $"/Length {data.Length} >>\nstream\n{stream}\nendstream"));
        var source = Assert.Single(PageInterpreter.Build(doc, doc.Pages[0]).Images);
        var rgba = Assert.IsType<DecodedImage>(PdfImageDecoder.Decode(source, doc)).Rgba;
        var black = D1Bitmap(width, height, (x, y) => rgba[(y * width + x) * 4] == 0);
        return (D1Picture(black, width), doc.Problems.Contains(Tr.T(D1DamagedNotice)));
    }

    // ------------------------------------------------------------ the file header in the image stream

    /// <summary>
    /// ISO 32000-2, 7.4.7, sentences 15 and 20–24 (the JBIG2 file header shall not be present), with ITU-T T.88, D.4.1 to D.4.3: an image stream
    /// that begins with the header of a stand-alone file — sequential with the number of pages 1, sequential without the number of pages,
    /// sequential with bit 3 of the flags set (a coloured region, of which the file has none), and random access with the end of file segment as
    /// the last header — and then holds the segments of the page without an end of page. The header changes nothing in the image: the page is
    /// read as without it, directly in the decoder and as the stream of an image XObject, not reported as damaged; the header is noted
    /// („header“), the end of file of the random-access file as an end („end“; S-A A319).
    /// </summary>
    [Theory]
    [InlineData("sequential, number of pages 1")]
    [InlineData("sequential, number of pages unknown")]
    [InlineData("sequential, bit 3")]
    [InlineData("random access")]
    public void Dv2_FileHeaderInTheImageStream_ReadAsWithoutItAndNoted(string file)
    {
        var segments = Dv2BothHalves();
        (byte[] Data, string[] Expected) c = file switch
        {
            "sequential, number of pages 1" => (D9Sequential(0x01, 1, segments), ["header"]),
            "sequential, number of pages unknown" => (D9Sequential(0x03, null, segments), ["header"]),
            "sequential, bit 3" => (D9Sequential(0x09, 1, segments), ["header"]),
            _ => (D9RandomAccess(0x02, null, [.. segments, Dv2EndOfFile(3)]), ["end", "header"]),
        };
        var (plain, plainTruncated, plainDeviations) = Dv2Decode([.. segments.SelectMany(s => s)]);
        Assert.Equal(Dv2Picture(true, true), plain);
        Assert.False(plainTruncated);
        Assert.Empty(plainDeviations);

        var (image, truncated, deviations) = Dv2Decode(c.Data);
        Assert.Equal(Dv2Picture(true, true), image);
        Assert.False(truncated);
        Assert.Equal(c.Expected, deviations);

        var (painted, damaged) = Dv2InAPdfImage(c.Data);
        Assert.Equal(Dv2Picture(true, true), painted);
        Assert.False(damaged);
    }

    /// <summary>
    /// ITU-T T.88, D.4.2, sentence 15: bits 4 to 7 of the file header flags are reserved and 0. A sequential file of unknown number of pages in
    /// an image stream with bit 4, bit 7 and all of bits 4 to 7 set, then the segments of one page: the same image as with the bits 0, not
    /// reported as damaged; the bits are noted like the other reserved bits („reserved“, S-A A319), the header as in a PDF image (ISO 32000-2,
    /// 7.4.7, sentence 22: „header“). With the bits 0 only the header is noted.
    /// </summary>
    [Theory]
    [InlineData(0x03, false)]
    [InlineData(0x13, true)]
    [InlineData(0x83, true)]
    [InlineData(0xF3, true)]
    public void Dv2_FileHeaderReservedFlagBits_SameImageAndNoted(int flags, bool reserved)
    {
        var (image, truncated, deviations) = Dv2Decode(D9Sequential(flags, null, Dv2BothHalves()));
        Assert.Equal(Dv2Picture(true, true), image);
        Assert.False(truncated);
        string[] expected = reserved ? ["header", "reserved"] : ["header"];
        Assert.Equal(expected, deviations);
    }

    // ------------------------------------------------------------ end of page, end of file, a second page information

    /// <summary>
    /// ISO 32000-2, 7.4.7, sentence 22 (no end of page and no end of file segment in a PDF image), with ITU-T T.88, 7.4.9, sentences 2–4 and
    /// 7.4.11, sentences 2–4: an image stream whose last segment is an end of page (with no data, or with four bytes of data its length field
    /// is not to have), an end of page followed by an end of file, or an end of file alone. Each ends the page after all its regions: the image
    /// is whole, not reported as damaged; the end is noted („end“), the data of the end of page as well („length“; S-A A319).
    /// </summary>
    [Theory]
    [InlineData("end of page")]
    [InlineData("end of page with four bytes of data")]
    [InlineData("end of page and end of file")]
    [InlineData("end of file")]
    public void Dv2_EndOfPageOrEndOfFileAsTheLastSegment_TheWholeImageAndNoted(string end)
    {
        (byte[] Last, string[] Expected) c = end switch
        {
            "end of page" => (Dv2EndOfPage(3), ["end"]),
            "end of page with four bytes of data" => (Dv2EndOfPage(3, length: 4), ["end", "length"]),
            "end of page and end of file" => ([.. Dv2EndOfPage(3), .. Dv2EndOfFile(4)], ["end"]),
            _ => (Dv2EndOfFile(3), ["end"]),
        };
        var (image, truncated, deviations) = Dv2Decode([.. Dv2BothHalves().SelectMany(s => s), .. c.Last]);
        Assert.Equal(Dv2Picture(true, true), image);
        Assert.False(truncated);
        Assert.Equal(c.Expected, deviations);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.7, sentences 15 and 20–24, with ITU-T T.88, 7.4.9, sentence 4 (the end of page is the last segment of its page), 7.4.11,
    /// sentence 2 (the end of file is the last segment) and D.3, sentences 5–7 (the end marker FF AB is no part of the data): the page of the
    /// left half, then an end of page or an end of file, and behind it nothing; one, two or ten bytes that are no segment; the end marker; a
    /// further generic region of page 1 (the right half); an end of file. The end ends the reading („end“, S-A A319): the right half is never
    /// drawn. Bytes and a region of the page behind the end are a rest the page does not explain — the image is reported as damaged („rest“,
    /// S-A A318), directly and as the stream of an image XObject; the end marker and an end of file behind an end of page are passed over
    /// (S-A A319).
    /// </summary>
    [Theory]
    [InlineData("end of page", "nothing")]
    [InlineData("end of page", "1 byte")]
    [InlineData("end of page", "2 bytes")]
    [InlineData("end of page", "10 bytes")]
    [InlineData("end of page", "end marker")]
    [InlineData("end of page", "region of page 1")]
    [InlineData("end of page", "end of file")]
    [InlineData("end of file", "3 bytes")]
    [InlineData("end of file", "region of page 1")]
    public void Dv2_WhatFollowsTheEndOfPageOrEndOfFile_NotReadAndARestReported(string end, string behind)
    {
        (byte[] Following, string[] Expected, bool Damage) c = behind switch
        {
            "nothing" => ([], ["end"], false),
            "1 byte" => ([0x5A], ["end", "rest"], true),
            "2 bytes" => ([0x5A, 0x3C], ["end", "rest"], true),
            "10 bytes" => ([.. Enumerable.Repeat((byte)0x5A, 10)], ["end", "rest"], true),
            "3 bytes" => ([0x5A, 0x3C, 0x12], ["end", "rest"], true),
            "end marker" => ([0xFF, 0xAB], ["end", "marker"], false),
            "region of page 1" => (Dv2Right(3), ["end", "rest"], true),
            _ => (Dv2EndOfFile(3), ["end"], false),
        };
        byte[] data = [.. Dv2Page(0), .. Dv2Left(1), .. end == "end of page" ? Dv2EndOfPage(2) : Dv2EndOfFile(2), .. c.Following];
        var (image, truncated, deviations) = Dv2Decode(data);
        Assert.Equal(Dv2Picture(true, false), image);
        Assert.Equal(c.Damage, truncated);
        Assert.Equal(c.Expected, deviations);

        var (painted, damaged) = Dv2InAPdfImage(data);
        Assert.Equal(Dv2Picture(true, false), painted);
        Assert.Equal(c.Damage, damaged);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.7, sentences 15 and 20–24 (one page in a PDF image), with ITU-T T.88, 7.4.8 (the page information begins a page) and
    /// 7.3.2: a second page information of page 1 in the image stream ends the page of the first („end“, S-A A319). Behind it a generic region
    /// of page 1 (the right half) — with no globals and with globals that hold a symbol dictionary — is not read: the image is the first page,
    /// reported as damaged („rest“, S-A A318). As the last segment, alone or followed by the end marker FF AB (ITU-T T.88, D.3), it ends the
    /// page and changes nothing: the image is whole, not reported as damaged.
    /// </summary>
    [Theory]
    [InlineData("region behind", false)]
    [InlineData("region behind", true)]
    [InlineData("last", false)]
    [InlineData("last", true)]
    [InlineData("last, end marker", false)]
    public void Dv2_SecondPageInformation_EndsThePage(string variant, bool globalsWithADictionary)
    {
        var globals = globalsWithADictionary ? D5Segment(0, 0, 0, D5Dictionary(D5Bitmap.Of("##", "#."))) : null;
        (byte[] Following, string[] Expected, bool Damage) c = variant switch
        {
            "region behind" => (Dv2Right(3), ["end", "rest"], true),
            "last" => ([], ["end"], false),
            _ => ([0xFF, 0xAB], ["end", "marker"], false),
        };
        if (globals is not null)
        {
            var (plain, plainTruncated, plainDeviations) = Dv2Decode([.. Dv2Page(0), .. Dv2Left(1)], globals);
            Assert.Equal(Dv2Picture(true, false), plain);
            Assert.False(plainTruncated);
            Assert.Empty(plainDeviations);
        }
        var (image, truncated, deviations) = Dv2Decode([.. Dv2Page(0), .. Dv2Left(1), .. Dv2Page(2), .. c.Following], globals);
        Assert.Equal(Dv2Picture(true, false), image);
        Assert.Equal(c.Damage, truncated);
        Assert.Equal(c.Expected, deviations);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.7, sentences 15, 20–24 (one page, no file header, no end of page in a PDF image), with ITU-T T.88, D.4.3, sentence 3:
    /// a stand-alone sequential file of two pages with the number of pages 2 — each page its page information, a generic region and an end of
    /// page, page 1 with the left half, page 2 with the right half —, then the end of file, as the stream of an image XObject. The image is
    /// page 1: the right half of page 2 is not drawn. The segments of another page behind the end of page 1 are no rest of page 1 and the image
    /// is not reported as damaged; the header and the end are noted („header“, „end“; S-A A319).
    /// </summary>
    [Fact]
    public void Dv2_StandAloneFileOfTwoPages_TheFirstPageOnly()
    {
        var file = D9Sequential(0x01, 2,
        [
            Dv2Page(0), Dv2Left(1), Dv2EndOfPage(2),
            Dv2Page(3, page: 2), Dv2Right(4, page: 2), Dv2EndOfPage(5, page: 2), Dv2EndOfFile(6),
        ]);
        var (image, truncated, deviations) = Dv2Decode(file);
        Assert.Equal(Dv2Picture(true, false), image);
        Assert.False(truncated);
        Assert.Equal(["end", "header"], deviations);

        var (painted, damaged) = Dv2InAPdfImage(file);
        Assert.Equal(Dv2Picture(true, false), painted);
        Assert.False(damaged);
    }

    // ------------------------------------------------------------ the random-access organisation

    /// <summary>
    /// ITU-T T.88, D.2, sentences 6 and 7, with 7.4.11, sentence 2 and D.3, sentences 5–7: a stand-alone file in the random-access organisation
    /// (flags 0x02) — the headers of the page information, the region of the left half and the end of file, then their data — and behind the
    /// data nothing; one, three or ten bytes that are no segment; a whole further segment of page 1 (the right half); the end marker FF AB. As in
    /// the sequential organisation, what follows the data of the end of file is a rest: the image is reported as damaged („rest“, S-A A318),
    /// directly and as the stream of an image XObject, and the right half is not drawn; the end marker is passed over (S-A A319). The header
    /// and the end of file are noted („header“, „end“).
    /// </summary>
    [Theory]
    [InlineData("nothing")]
    [InlineData("1 byte")]
    [InlineData("3 bytes")]
    [InlineData("10 bytes")]
    [InlineData("segment")]
    [InlineData("end marker")]
    public void Dv2_RandomAccess_WhatFollowsTheDataLikeSequential(string behind)
    {
        (byte[] Following, string[] Expected, bool Damage) c = behind switch
        {
            "nothing" => ([], ["end", "header"], false),
            "1 byte" => ([0x5A], ["end", "header", "rest"], true),
            "3 bytes" => ([0x5A, 0x3C, 0x12], ["end", "header", "rest"], true),
            "10 bytes" => ([.. Enumerable.Repeat((byte)0x5A, 10)], ["end", "header", "rest"], true),
            "segment" => (Dv2Right(3), ["end", "header", "rest"], true),
            _ => ([0xFF, 0xAB], ["end", "header", "marker"], false),
        };
        byte[] file = [.. D9RandomAccess(0x02, null, [Dv2Page(0), Dv2Left(1), Dv2EndOfFile(2)]), .. c.Following];
        var (image, truncated, deviations) = Dv2Decode(file);
        Assert.Equal(Dv2Picture(true, false), image);
        Assert.Equal(c.Damage, truncated);
        Assert.Equal(c.Expected, deviations);

        var (painted, damaged) = Dv2InAPdfImage(file);
        Assert.Equal(Dv2Picture(true, false), painted);
        Assert.Equal(c.Damage, damaged);
    }

    /// <summary>
    /// ITU-T T.88, 7.2.7, sentences 3, 5–7 (an immediate generic region may give its length as 0xFFFFFFFF; with MMR its data end with 0x00 0x00
    /// and the row count; no organisation is excepted), with D.1 and D.2: the same page — page information and an MMR region of 16 × 8 of
    /// unknown length, its data ending with EOFB, then end of page and end of file — as a sequential file and as a random-access file (all
    /// headers before the data). The region is found in both by its end sequence: the same image, not reported as damaged, the same notes
    /// („header“, „end“); embedded without the header and the ends, the image as well, nothing noted.
    /// </summary>
    [Fact]
    public void Dv2_RandomAccess_RegionOfUnknownLength_SameImageAsSequential()
    {
        byte[] region =
        [
            0, 0, 0, 1, 38, 0, 1, 0xFF, 0xFF, 0xFF, 0xFF,
            .. D1RegionInfo(16, 8, 0, 0, 0), 0x01, .. D1Mmr(D1Sample, 16, 8), 0x00, 0x00, .. D1U32(8),
        ];
        var (embedded, embeddedTruncated, embeddedDeviations) = D1Decode([.. Dv2Page(0), .. region], 16, 8);
        Assert.Equal(D1Picture(D1Sample, 16), D1Picture(embedded, 16));
        Assert.False(embeddedTruncated);
        Assert.Empty(embeddedDeviations);

        byte[][] segments = [Dv2Page(0), region, Dv2EndOfPage(2), Dv2EndOfFile(3)];
        foreach (var file in new[] { D9Sequential(0x03, null, segments), D9RandomAccess(0x02, null, segments) })
        {
            var (image, truncated, deviations) = D1Decode(file, 16, 8);
            Assert.Equal(D1Picture(D1Sample, 16), D1Picture(image, 16));
            Assert.False(truncated);
            Assert.Equal(["end", "header"], deviations);
        }
    }

    // ------------------------------------------------------------ order and numbers of the segments

    /// <summary>
    /// ISO 32000-2, 7.4.7, NOTE 3 (segments should appear in increasing order) with ITU-T T.88, D.1, sentence 7, D.2, sentence 8 and D.3,
    /// sentence 3: segments without references whose numbers do not increase — the page information 5 before the region 2, the page
    /// information 9 before the region 4, two regions with the same number, the page information and a region with the same number — in the
    /// embedded image stream, in a sequential and in a random-access file. They are read in the order they stand: the same image as with
    /// increasing numbers, not reported as damaged, the order noted („numbers“, S-A A319; the files also „header“ and „end“). The numbers are
    /// compared within each stream: globals whose symbol dictionary has the number 7, before an image stream numbered from 0, note nothing.
    /// </summary>
    [Theory]
    [InlineData("embedded, increasing")]
    [InlineData("embedded, page 5 before region 2")]
    [InlineData("embedded, the same number twice")]
    [InlineData("embedded, page and region the same number")]
    [InlineData("sequential, page 9 before region 4")]
    [InlineData("sequential, the same number twice")]
    [InlineData("random access, page 9 before region 4")]
    [InlineData("random access, the same number twice")]
    [InlineData("globals numbered higher")]
    public void Dv2_SegmentNumbersNotIncreasing_ReadInTheOrderTheyStandAndNoted(string variant)
    {
        byte[] Embedded(params byte[][] segments) => [.. segments.SelectMany(s => s)];
        (byte[] Data, byte[]? Globals, string[] Expected) c = variant switch
        {
            "embedded, increasing" => (Embedded(Dv2BothHalves()), null, []),
            "embedded, page 5 before region 2" => (Embedded(Dv2Page(5), Dv2Left(2), Dv2Right(3)), null, ["numbers"]),
            "embedded, the same number twice" => (Embedded(Dv2Page(0), Dv2Left(1), Dv2Right(1)), null, ["numbers"]),
            "embedded, page and region the same number" => (Embedded(Dv2Page(1), Dv2Left(1), Dv2Right(2)), null, ["numbers"]),
            "sequential, page 9 before region 4" => (
                D9Sequential(0x03, null, [Dv2Page(9), Dv2Left(4), Dv2Right(6), Dv2EndOfPage(7), Dv2EndOfFile(8)]), null, ["end", "header", "numbers"]),
            "sequential, the same number twice" => (
                D9Sequential(0x03, null, [Dv2Page(0), Dv2Left(1), Dv2Right(1), Dv2EndOfPage(2), Dv2EndOfFile(3)]), null, ["end", "header", "numbers"]),
            "random access, page 9 before region 4" => (
                D9RandomAccess(0x02, null, [Dv2Page(9), Dv2Left(4), Dv2Right(6), Dv2EndOfPage(7), Dv2EndOfFile(8)]), null, ["end", "header", "numbers"]),
            "random access, the same number twice" => (
                D9RandomAccess(0x02, null, [Dv2Page(0), Dv2Left(1), Dv2Right(1), Dv2EndOfFile(2)]), null, ["end", "header", "numbers"]),
            _ => (Embedded(Dv2BothHalves()), D5Segment(7, 0, 0, D5Dictionary(D5Bitmap.Of("##", "#."))), []),
        };
        var (image, truncated, deviations) = Dv2Decode(c.Data, c.Globals);
        Assert.Equal(Dv2Picture(true, true), image);
        Assert.False(truncated);
        Assert.Equal(c.Expected, deviations);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.7, sentences 23 and 24, with ITU-T T.88, 7.4.8 (the page information comes first for its page) and 7.3: in an image
    /// stream without globals, segments the page uses stand before its page information — (a) the symbol dictionary a text region behind uses,
    /// (b) the table segment a Huffman text region behind selects (SBHUFFFS 3), (c) the intermediate generic region a refinement behind refines.
    /// The numbers increase. Each is read and used as when it follows the page information: the same image, not reported as damaged; the order
    /// is noted („order“, S-A A319).
    /// </summary>
    [Theory]
    [InlineData("symbol dictionary")]
    [InlineData("table")]
    [InlineData("intermediate region")]
    public void Dv2_SegmentsBeforeThePageInformation_ReadAndUsedAndNoted(string before)
    {
        byte[] usual, early;
        byte[] expected;
        switch (before)
        {
            case "symbol dictionary":
            {
                D5Bitmap[] symbols = [D5Bitmap.Of("#..#", ".##.", "#..#"), D5Bitmap.Of("###", "#.#", "###")];
                var dictionary = D5Dictionary(symbols);
                (int Id, int X)[] placed = [(0, 1), (1, 7), (0, 12)];
                var text = D5TextLine(16, 3, symbols, placed);
                usual = [.. D5PageInfo(16, 3), .. D5Segment(1, 0, dictionary), .. D5Segment(2, 6, text, 1)];
                early = [.. Dv2Segment(0, 0, 1, dictionary), .. Dv2Page(1, width: 16, height: 3), .. Dv2Segment(2, 6, 1, text, 0)];
                expected = D5Expected(16, 3, symbols, placed);
                break;
            }
            case "table":
            {
                var text = D6HuffmanText(0x0011, 0x0003, "0 0 0 0 01");
                usual = D7PageOfTables("0", D6Table(0));
                early =
                [
                    .. Dv2Segment(0, 53, 1, D6Table(0)), .. Dv2Page(1, width: 8, height: 4), .. Dv2Segment(2, 0, 1, D5BlackDot()),
                    .. Dv2Segment(3, 6, 1, text, 0, 2),
                ];
                expected = [0x7F, 0xFF, 0xFF, 0xFF];
                break;
            }
            default:
            {
                byte[] rows = [0x38, 0x38];
                usual = [.. D8PageInfo(8, 2, flags: 0x22), .. D8MmrRegion(1, type: 36), .. D8Refinement(2, 42, rows, rows, 2, referred: 1)];
                early = [.. D8MmrRegion(0, type: 36), .. Dv2Page(1, flags: 0x22, width: 8, height: 2), .. D8Refinement(2, 42, rows, rows, 2, referred: 0)];
                expected = [0xC7, 0xC7];
                break;
            }
        }
        var (width, height) = before switch { "symbol dictionary" => (16, 3), "table" => (8, 4), _ => (8, 2) };
        var (reference, referenceTruncated, referenceDeviations) = D5Decode(usual, width, height);
        Assert.Equal(expected, reference);
        Assert.False(referenceTruncated);
        Assert.Empty(referenceDeviations);

        var (image, truncated, deviations) = D5Decode(early, width, height);
        Assert.Equal(expected, image);
        Assert.False(truncated);
        Assert.Equal(["order"], deviations);
    }

    // ------------------------------------------------------------ page 0 in the image stream

    /// <summary>
    /// ITU-T T.88, 7.4.12, sentence 3 (the first profiles segment is the first segment of the data and of no page), with ISO 32000-2, 7.4.7,
    /// sentences 24 and 28 (the image stream holds page 1, the globals page 0): a profiles segment of page 0 (one profile) at the start of an
    /// image stream without globals, then the page of both halves. It changes nothing in the image: the same image, not reported as damaged,
    /// noted („profile-page“, S-A A319). The same segment in the globals is where PDF puts it: nothing noted.
    /// </summary>
    [Fact]
    public void Dv2_ProfilesSegmentOfPage0_InTheImageStreamNoted_InTheGlobalsNot()
    {
        var profiles = Dv2Segment(0, 52, 0, [.. D1U32(1), .. D1U32(1)]);
        var (image, truncated, deviations) = Dv2Decode([.. profiles, .. Dv2Page(1), .. Dv2Left(2), .. Dv2Right(3)]);
        Assert.Equal(Dv2Picture(true, true), image);
        Assert.False(truncated);
        Assert.Equal(["profile-page"], deviations);

        (image, truncated, deviations) = Dv2Decode([.. Dv2BothHalves().SelectMany(s => s)], profiles);
        Assert.Equal(Dv2Picture(true, true), image);
        Assert.False(truncated);
        Assert.Empty(deviations);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.7, sentences 15, 23 and 24 (every segment of the image stream is of page 1; page 0 belongs in the globals), with ITU-T
    /// T.88, 7.3.2, sentence 2 (a region is associated with some page): behind the page information of page 1, the generic region of the left
    /// half with the page association 0. It is read as a segment of the image — the image is that with page 1 — and the image is reported as
    /// damaged („page“, S-A A318), as with page 2; as the stream of an image XObject the document reports the damaged stream.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Dv2_RegionOfAnotherPageInTheImageStream_ReadAndReported(int page)
    {
        byte[] data = [.. Dv2Page(0), .. Dv2Left(1, page), .. Dv2Right(2)];
        var (image, truncated, deviations) = Dv2Decode(data);
        Assert.Equal(Dv2Picture(true, true), image);
        Assert.True(truncated);
        Assert.Equal(["page"], deviations);

        var (painted, damaged) = Dv2InAPdfImage(data);
        Assert.Equal(Dv2Picture(true, true), painted);
        Assert.True(damaged);
    }
}
