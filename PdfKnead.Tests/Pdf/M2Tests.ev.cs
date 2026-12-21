using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Filters.Jpeg;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Graphics.Icc;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Core.Scanning.Escl;
using Xunit;
using static PdfKnead.Tests.Pdf.TestPdf;
using W = PdfKnead.Tests.Pdf.TestJpegWriter;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, part M2e, the review of its rows: what the decoder, the image export, Clean up and the scanning take from parts of
/// a JPEG the standards define for one place only — the conditioning at SOI, the Adobe marker and the profile before the first scan, the
/// quantisation tables and the DNL segment of the 8-bit process, the blocks of a component alone in a scan.
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>The typical Huffman tables of ITU-T T.81, K.3 for the destinations 0 (luminance) and 1 (chrominance).</summary>
    private static Dictionary<(int Class, int Destination), (byte[] Counts, byte[] Symbols)> EvTypical() => new()
    {
        [(0, 0)] = W.Typical[0], [(0, 1)] = W.Typical[1], [(1, 0)] = W.Typical[2], [(1, 1)] = W.Typical[3],
    };

    /// <summary>A sequential image of three components sampled 1 × 1, one scan per component, with what <paramref name="beforeScan"/> gives.</summary>
    private static byte[] EvThreeScans(Func<int, byte[]?>? beforeScan = null, int components = 3)
    {
        byte[][] quant = [W.Quant(4), W.Quant(6)];
        var comps = W.Components(32, 16, components, 1, 1, quant);
        W.Scan[] scans = [.. Enumerable.Range(0, components).Select(i => new W.Scan([i], 0, 63, 0, 0))];
        return W.Huffman(32, 16, comps, quant, scans, 0xC0, i => i == 0 ? EvTypical() : null, beforeScan);
    }

    /// <summary>An Adobe marker (ITU-T T.872, 6.5.3) with version 100, no flags and the transform.</summary>
    private static byte[] EvAdobe(int transform) => E9Segment(0xEE, [.. "Adobe"u8, 0, 100, 0, 0, 0, 0, (byte)transform]);

    /// <summary>
    /// ITU-T T.81, E.2.1, sentence 4 and B.2.4.3, sentence 3: SOI sets the conditioning tables of the arithmetic coding to their defaults
    /// (L = 0, U = 1, Kx = 5; F.1.4.4.1.4, F.1.4.4.2.1); table-specification data carry quantisation and Huffman tables to the image behind them,
    /// no conditioning (B.5, sentence 2). Table-specification data with a DAC segment of other conditions (L = 2, U = 5, Kx = 40), then in the
    /// same data SOI and an arithmetically coded image without DAC, coded with the defaults: the image reads as without the data before it.
    /// </summary>
    [Fact]
    public void EvSoi_SetsTheArithmeticConditioningToItsDefaults()
    {
        byte[][] quant = [W.Quant(4)];
        var image = W.Write(48, 32, W.Components(48, 32, 1, 1, 1, quant), quant);
        byte[] tables = [0xFF, 0xD8, .. E9Segment(0xCC, 0x00, 0x52, 0x10, 40), 0xFF, 0xD9];
        var alone = JpegDecoder.Decode(image);
        var behind = JpegDecoder.Decode([.. tables, .. image]);
        Assert.False(alone.Damaged);
        Assert.False(behind.Damaged);
        Assert.Equal(alone.Samples, behind.Samples);
    }

    /// <summary>
    /// ITU-T T.872, 6.5.3 with the reading AUS-78: the last Adobe marker before the first scan decides the colour transform; one behind it
    /// does not count — as the three reference readers read it. The decoder, the transform the export and the JPEG files take
    /// (<see cref="JpegHeader.AdobeTransform"/>) and the reading of JPEG files (<see cref="JpegFile"/>) say the same: three components with a
    /// marker of transform 0 only between the first and the second scan read as YCbCr (as without the marker); two markers before the scan,
    /// first 1 then 0, read as RGB; four components with a marker of transform 2 only behind the first scan read as without it.
    /// </summary>
    [Fact]
    public void EvAdobeMarker_TheLastBeforeTheFirstScanDecides()
    {
        var plain = EvThreeScans();
        var behind = EvThreeScans(i => i == 1 ? EvAdobe(0) : null);
        Assert.Equal(JpegDecoder.Decode(plain).Samples, JpegDecoder.Decode(behind).Samples);
        Assert.Null(JpegHeader.AdobeTransform(behind));

        byte[] two = [0xFF, 0xD8, .. EvAdobe(1), .. EvAdobe(0), .. plain.AsSpan(2)];
        byte[] zero = [0xFF, 0xD8, .. EvAdobe(0), .. plain.AsSpan(2)];
        Assert.Equal(JpegDecoder.Decode(zero).Samples, JpegDecoder.Decode(two).Samples);
        Assert.NotEqual(JpegDecoder.Decode(plain).Samples, JpegDecoder.Decode(two).Samples);
        Assert.Equal(0, JpegHeader.AdobeTransform(two));

        var cmyk = EvThreeScans(components: 4);
        var cmykBehind = EvThreeScans(i => i == 1 ? EvAdobe(2) : null, components: 4);
        Assert.Equal(JpegFile.Decode(cmyk)!.Pixels, JpegFile.Decode(cmykBehind)!.Pixels);
        Assert.Equal(JpegDecoder.Decode(cmyk).Samples, JpegDecoder.Decode(cmykBehind).Samples);
    }

    /// <summary>
    /// ITU-T T.872, 6.5.2 with ISO 32000-2, 8.9.5.1: in a PDF the colour space decides the colours, outside PDF the profile in the file. „Bild
    /// speichern“ of a JPEG with a profile segment of its own in DeviceGray and DeviceRGB writes a file without a profile (grey and RGB as the
    /// display shows them); in DeviceCMYK (complemented, with its Adobe marker) one with the profile the display takes for CMYK — the built-in
    /// one of a file without output intent, as the CMYK images saved as TIFF get it —, never the file's own.
    /// </summary>
    [Fact]
    public void EvImageExportOfAJpegInADeviceSpace_LeavesItsOwnProfileOut()
    {
        byte[] own = [.. "EIGENESPROFIL"u8];
        byte[] ownSegment = E9Segment(0xE2, [.. "ICC_PROFILE\0"u8, 1, 1, .. own]);
        byte[][] quant = [W.Quant(4), W.Quant(6)];
        var cmyk = W.Baseline(24, 16, W.Components(24, 16, 4, 1, 1, quant), quant, withTables: true, adobe: 0);
        foreach (var (space, plain, decode) in new (string, byte[], PdfArray?)[]
                 {
                     ("DeviceGray", E9EncoderJpeg(24, 16, 1), null),
                     ("DeviceRGB", E9EncoderJpeg(24, 16, 3), null),
                     ("DeviceCMYK", cmyk, new PdfArray([.. Enumerable.Range(0, 8).Select(i => (PdfObject)PdfInteger.Of(1 - i % 2))])),
                 })
        {
            byte[] jpeg = [0xFF, 0xD8, .. ownSegment, .. plain.AsSpan(2)];
            using var doc = PdfDocument.Open(E11Page(jpeg, 24, 16, space, decode));
            var exported = ImageExport.Export(doc, E11Source(doc));
            Assert.Equal(ImageExportFormat.Jpeg, exported.Format);
            Assert.Equal(-1, exported.Data.AsSpan().IndexOf(own));
            var parts = E11ProfileSegments(exported.Data);
            if (space != "DeviceCMYK")
            {
                Assert.Empty(parts);
                continue;
            }
            var profile = CmykProfile.Bytes();
            Assert.Equal(JpegIccProfile.Segments(profile).Count, parts.Count);
            var first = parts[0].At;
            var length = exported.Data[first + 2] << 8 | exported.Data[first + 3];
            Assert.Equal(profile.AsSpan(0, length - 16).ToArray(), exported.Data[(first + 18)..(first + 2 + length)]);
        }
    }

    /// <summary>
    /// ITU-T T.872, 6.5.2 with the reading AUS-72: a profile comes from the segments before the first scan; one behind it belongs to no profile.
    /// The image information and Clean up („Metadaten“) say the same: (a) the sRGB profile in two segments, the first before the first scan,
    /// the second between the first and the second scan; (b) the whole profile in one segment between the scans — neither names a profile, and
    /// Clean up removes the segments, which carry only data. The samples stay.
    /// </summary>
    [Fact]
    public void EvCleanUp_ProfilePartsBehindTheFirstScan_BelongToNoProfile()
    {
        var srgb = CalibratedProfile.Srgb();
        var half = srgb.Length / 2;
        foreach (var data in new[]
                 {
                     EvThreeScans(i => i switch { 0 => E11ProfilePart(srgb.AsSpan(..half), 1, 2), 1 => E11ProfilePart(srgb.AsSpan(half..), 2, 2), _ => null }),
                     EvThreeScans(i => i == 1 ? E11ProfilePart(srgb, 1, 1) : null),
                 })
        {
            Assert.Null(ImageMetadata.FromJpeg(data)!.IccProfile);
            var cleaned = ObjectMetadata.Jpeg(data) ?? data;
            Assert.Equal(-1, cleaned.AsSpan().IndexOf("ICC_PROFILE\0"u8));
            Assert.Equal(JpegDecoder.Decode(data).Samples, JpegDecoder.Decode(cleaned).Samples);
        }
    }

    /// <summary>
    /// ITU-T T.81, B.2.4.2, Table B.5 with Annex C and the reading AUS-79: a Huffman table has at most 256 values — they are 8-bit symbols, each
    /// with one code. An image with an extra DHT segment for a destination no scan names: with 256 values (255 codes of 8 bits, one of 9) it
    /// decodes as without the segment; with 257 values it is refused.
    /// </summary>
    [Fact]
    public void EvHuffmanTableOfMoreThan256Values_Refused()
    {
        byte[][] quant = [W.Quant(4)];
        var jpeg = W.Baseline(24, 16, W.Components(24, 16, 1, 1, 1, quant), quant, withTables: true);
        var sos = TeSegment(jpeg, 0xDA);
        byte[] With(int nine)
        {
            byte[] counts = [0, 0, 0, 0, 0, 0, 0, 255, (byte)nine, 0, 0, 0, 0, 0, 0, 0];
            byte[] values = [.. Enumerable.Range(0, 255 + nine).Select(i => (byte)i)];
            return [.. jpeg.AsSpan(0, sos), .. E3Segment(0xC4, [0x13, .. counts, .. values]), .. jpeg.AsSpan(sos)];
        }
        Assert.Equal(JpegDecoder.Decode(jpeg).Samples, JpegDecoder.Decode(With(1)).Samples);
        Assert.Throws<JpegException>(() => JpegDecoder.Decode(With(2)));
    }

    /// <summary>
    /// ITU-T T.872, 6.5.2 and 6.5.3 with the readings AUS-72 and AUS-78: an Adobe marker and the parts of a profile behind the first scan say
    /// nothing — the display reads the image as without them. „Bild speichern“ (in DeviceRGB) and Clean up („Metadaten“) leave them out, so that
    /// no program that takes the last marker of a file or gathers the parts of a profile wherever they stand reads the image otherwise; also
    /// when the export takes the number of lines of a DNL segment into the frame header and drops the segment, which stands before them. The
    /// samples stay.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EvMarkersBehindTheFirstScan_ExportAndCleanUpLeaveThemOut(bool dnl)
    {
        var srgb = CalibratedProfile.Srgb();
        byte[] behind = [.. EvAdobe(0), .. E11ProfilePart(srgb, 1, 1)];
        var data = EvThreeScans(i => i == 1 ? dnl ? [.. E3Segment(0xDC, 0, 16), .. behind] : behind : null);
        if (dnl)
        {
            var sof = TeSegment(data, 0xC0);
            (data[sof + 5], data[sof + 6]) = (0, 0);
        }
        var samples = JpegDecoder.Decode(data).Samples;
        Assert.Equal(JpegDecoder.Decode(EvThreeScans()).Samples, samples);

        using var doc = PdfDocument.Open(E11Page(data, 32, 16, "DeviceRGB"));
        var exported = ImageExport.Export(doc, E11Source(doc)).Data;
        var cleaned = ObjectMetadata.Jpeg(data) ?? data;
        foreach (var written in new[] { exported, cleaned })
        {
            Assert.Equal(-1, written.AsSpan().IndexOf("Adobe"u8));
            Assert.Equal(-1, written.AsSpan().IndexOf("ICC_PROFILE\0"u8));
            Assert.Equal(samples, JpegDecoder.Decode(written).Samples);
        }
        Assert.Equal(-1, exported.AsSpan().IndexOf([(byte)0xFF, (byte)0xDC]));
    }

    /// <summary>
    /// ITU-T T.872, 5 (the JPEG file interchange format: one or three components) together with 6.5.3 (four components behind an Adobe marker):
    /// a page a network scanner sends as JPEG of four components — CMYK without marker, behind a marker of transform 0, YCCK behind one of
    /// transform 2 — is taken as a JPEG file outside a PDF is read: in sRGB through the built-in CMYK profile, three channels, as
    /// <see cref="JpegFile"/> reads it; not refused as damaged.
    /// </summary>
    [Fact]
    public void EvScanning_AJpegOfFourComponents_ReadAsAJpegFile()
    {
        byte[][] quant = [W.Quant(4), W.Quant(6)];
        var comps = W.Components(32, 24, 4, 1, 1, quant);
        foreach (var adobe in new int?[] { null, 0, 2 })
        {
            var jpeg = W.Baseline(32, 24, comps, quant, withTables: true, adobe: adobe);
            var page = EsclImage.Decode(jpeg, "image/jpeg", 300);
            var file = JpegFile.Decode(jpeg)!;
            Assert.False(file.Damaged);
            Assert.Equal((32, 24, 3), (page.Width, page.Height, page.Channels));
            for (var i = 0; i < 32 * 24; i++)
                for (var c = 0; c < 3; c++)
                    Assert.Equal(file.Pixels[i * 4 + c], page.Pixels[i * 3 + c]);
        }
    }

    /// <summary>
    /// ITU-T T.81, B.2.4.1: a quantisation table has no step of 0 (Table B.4: 1 to 255 for Pq 0), and the 8-bit process takes Pq 0 only
    /// (sentence 46). A table with a step of 0, and a table of 16-bit steps in an image of 8 bits, are read with their values — 0 as 1 (S-A A97)
    /// — and the image is reported as damaged; the same image with the step 1 and 8-bit steps is not.
    /// </summary>
    [Fact]
    public void EvQuantisationTableWithAStepOfZeroOrSixteenBitSteps_ReportedAsDamaged()
    {
        byte[][] quant = [W.Quant(4)];
        var comps = W.Components(32, 16, 1, 1, 1, quant);
        var whole = W.Baseline(32, 16, comps, quant, withTables: true);
        var zeroTable = (byte[])quant[0].Clone();
        Assert.Equal(1, zeroTable[5]);
        zeroTable[5] = 0;
        var zero = W.Baseline(32, 16, comps, [zeroTable], withTables: true);
        // the same table in 16-bit steps (Pq 1): its segment rebuilt
        var dqt = TeSegment(whole, 0xDB);
        var length = whole[dqt + 2] << 8 | whole[dqt + 3];
        byte[] wide = [.. whole.AsSpan(0, dqt), .. E9Segment(0xDB, [0x10, .. quant[0].SelectMany(q => new byte[] { 0, q })]),
            .. whole.AsSpan(dqt + 2 + length)];

        var expected = JpegDecoder.Decode(whole);
        Assert.False(expected.Damaged);
        foreach (var data in new[] { zero, wide })
        {
            var image = JpegDecoder.Decode(data);
            Assert.True(image.Damaged);
            Assert.Equal(expected.Samples, image.Samples);
        }
    }

    /// <summary>
    /// ITU-T T.81, B.2.5 (Table B.10): a DNL segment has the length Ld = 4 and NL of 1 or more. One of the length 6 (NL and two bytes more) or with
    /// NL = 0 defines no number of lines: it is not taken — the lines come from /Height where the frame header says 0, otherwise from the
    /// header — and the image is reported as damaged. A DNL segment of the length 4 with the number of lines gives the same samples, unreported.
    /// </summary>
    [Fact]
    public void EvDnlOfAnotherLengthOrOfZeroLines_NotTaken_ReportedAsDamaged()
    {
        byte[][] quant = [W.Quant(4)];
        var plain = W.Baseline(32, 16, W.Components(32, 16, 1, 1, 1, quant), quant, withTables: true);
        var sof = TeSegment(plain, 0xC0);
        byte[] With(byte[] dnl, bool zeroLines)
        {
            var data = (byte[])plain.Clone();
            if (zeroLines) data[sof + 5] = data[sof + 6] = 0;
            return [.. data.AsSpan(0, data.Length - 2), .. dnl, 0xFF, 0xD9];
        }

        var valid = JpegDecoder.Decode(With([0xFF, 0xDC, 0x00, 0x04, 0x00, 0x10], true));
        Assert.False(valid.Damaged);
        Assert.Equal((32, 16), (valid.Width, valid.Height));
        foreach (var dnl in new byte[][] { [0xFF, 0xDC, 0x00, 0x06, 0x00, 0x10, 0x00, 0x00], [0xFF, 0xDC, 0x00, 0x04, 0x00, 0x00] })
            foreach (var zeroLines in new[] { true, false })
            {
                var image = JpegDecoder.Decode(With(dnl, zeroLines), new JpegOptions(PdfHeight: zeroLines ? 16 : 0));
                Assert.True(image.Damaged);
                Assert.Equal((32, 16), (image.Width, image.Height));
                Assert.Equal(valid.Samples, image.Samples);
            }
    }

    /// <summary>
    /// ITU-T T.81, A.1.1 and A.2.2: a component alone in a scan is coded block by block over its own samples, ⌈X × H / Hmax⌉ wide — also where
    /// Hmax / H is no whole number. A frame of two components with H 4 and H 3 (64 × 32), the first scan holding the one with H 3 (six blocks a
    /// row) in intervals of one row of blocks: the rows of a page the scanning counts while it arrives (<see cref="JpegLines.Count"/>) are 8
    /// for each row of blocks complete, as the decoder reads them; the whole data give the height.
    /// </summary>
    [Fact]
    public void EvScanLines_AComponentWhoseFactorDividesNoWholeNumber_CountedAsTheDecoderCountsItsBlocks()
    {
        short[][][] Blocks(int high, int wide) =>
            [.. Enumerable.Range(0, high).Select(y => Enumerable.Range(0, wide).Select(x => { var z = new short[64]; z[0] = (short)((x * 7 + y * 3) % 40 - 20); z[1] = 2; return z; }).ToArray())];
        W.Component[] comps = [new(1, 4, 1, 0, 0, 0, Blocks(4, 8)), new(2, 3, 1, 0, 0, 0, Blocks(4, 6))];
        byte[][] quant = [W.Quant(4)];
        var data = W.Huffman(64, 32, comps, quant, [new W.Scan([1], 0, 63, 0, 0), new W.Scan([0], 0, 63, 0, 0)], 0xC0,
            i => i == 0 ? EvTypical() : null, restartInterval: 6);
        Assert.False(JpegDecoder.Decode(data).Damaged);
        Assert.Equal((32, 32), JpegLines.Count(data, data.Length));

        // the restart markers of the first scan end its rows of blocks
        var start = TeSegment(data, 0xDA);
        var rows = 0;
        for (var p = start; p + 1 < data.Length && rows < 3; p++)
            if (data[p] == 0xFF && data[p + 1] is >= 0xD0 and <= 0xD7)
            {
                rows++;
                Assert.Equal((8 * rows, 32), JpegLines.Count(data, p + 2));
            }
        Assert.Equal(3, rows);
    }

    /// <summary>
    /// ITU-T T.81, B.3.1, sentences 1, 9–17 (the syntax of the hierarchical process: a DHP segment before the frames, EXP segments between
    /// them): the hierarchical process is no DCT image of PDF, the decoder refuses such data at the DHP segment. The ways that only walk the
    /// segments pass over DHP and EXP by their length — the check of the size before compressing finds the frame behind the DHP segment, the
    /// image info its size, the image export leaves the data as they are, „Bereinigen“ removes a comment and keeps DHP and EXP.
    /// </summary>
    [Fact]
    public void EvHierarchicalJpeg_SegmentWalkersPassOverDhpAndExp_DecodingRefuses()
    {
        var dhp = E3Segment(0xDE, 8, 0, 8, 0, 16, 1, 1, 0x11, 0);
        var exp = E3Segment(0xDF, 0x11);
        var comment = E3Segment(0xFE, [.. "EVKOMMENTAR"u8]);
        var data = E3Jpeg(E3Dqt, E3Dht, comment, dhp, E3Sof(0xC0, 16, 8), E3Sos(1), [0x00], exp);

        Assert.Throws<JpegException>(() => JpegDecoder.Decode(data));
        var frame = Assert.IsType<JpegFrameInfo>(JpegDecoder.ReadFrame(data));
        Assert.Equal((16, 8, 1, 0xC0), (frame.Width, frame.Height, frame.Components, frame.Marker));
        Assert.Equal((16, 8), ImageMetadata.FromJpeg(data)!.Size);
        Assert.Same(data, JpegHeader.Prepare(data, null, 8));
        var cleaned = Assert.IsType<byte[]>(ObjectMetadata.Jpeg(data));
        Assert.Equal(-1, cleaned.AsSpan().IndexOf("EVKOMMENTAR"u8));
        Assert.True(cleaned.AsSpan().IndexOf(dhp) > 0 && cleaned.AsSpan().IndexOf(exp) > 0, "DHP oder EXP beim Bereinigen entfernt");
    }

    /// <summary>
    /// ITU-T T.871, 7, sentence 12 and JFIF 1.02, 3, sentence 4 (Y, Cb and Cr clamped to 0–255 when RGB is turned into YCbCr), ITU-T T.871,
    /// 8, sentences 5–6 and JFIF 1.02, 4 (the first line on top) on the ways that cut a JPEG and write the part anew: an RGB image whose right
    /// half is pure blue above pure red — Cb of the blue and Cr of the red lie above 255 before the clamp —, its right half kept by
    /// „Bereinigen“ with „Verdeckte Teile von Bildern“ and by „Text und Bilder bearbeiten“, each without and with a soft mask: the written part
    /// shows blue at the top and red at the bottom. An encoder that let the values wrap round would give a dark and a light green.
    /// </summary>
    [Theory]
    [InlineData("Bereinigen", false)]
    [InlineData("Bereinigen", true)]
    [InlineData("Text und Bilder bearbeiten", false)]
    [InlineData("Text und Bilder bearbeiten", true)]
    public void EvCutJpegOfPureBlueAboveRed_ClampedAndTheFirstLineOnTop(string way, bool masked)
    {
        (int R, int G, int B)[] quadrants = [(128, 128, 128), (0, 0, 255), (128, 128, 128), (255, 0, 0)];
        var jpeg = Edv3RgbJpeg(32, 32, quadrants);
        var parms = Dict(("ColorTransform", PdfInteger.Of(0)));
        var cut = way == "Bereinigen" ? Edv3HiddenPartCut(jpeg, 32, "DeviceRGB", masked, parms) : Edv3Cropped(jpeg, 32, "DeviceRGB", masked, parms);
        var what = $"{way}, {(masked ? "mit" : "ohne")} Maske";
        Assert.Equal(16, cut.Width);
        var read = Edv3Read(cut.Data, cut.ColorTransform);
        Assert.Equal((16, 32), (read.Width, read.Height));
        Edv3AssertColours(read, what, 8, (8, 6, quadrants[1]), (8, 26, quadrants[3]));
    }
}
