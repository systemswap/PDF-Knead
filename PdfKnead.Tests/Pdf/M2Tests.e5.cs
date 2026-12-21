using PdfKnead.Core.Pdf.Filters.Jpeg;
using PdfKnead.Rendering;
using W = PdfKnead.Tests.Pdf.TestJpegWriter;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list e5: ITU-T T.81, D.1.8 (the end of an arithmetic coded segment: trailing zero bytes discarded, zero bits
/// supplied at the marker) and D.2.6 (Byte_in, Unstuff_0) — written from the sentences of the standard. The images come from the test writer
/// (<see cref="TestJpegWriter"/>), whose coder discards the trailing zero bytes of every segment (Discard_final_zeros, Figure D.15).
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    /// <summary>
    /// Three components 1 × 1 over 20 × 16 MCUs: the first 40 MCUs with the coefficients of the test writer, the 280 after them one flat light
    /// area (the same DC in every block, no AC, like the empty lower part of a scanned page) — a long run of the most probable decisions at the
    /// end of the scan (or of each restart interval), which the coder codes into zero bytes that it then leaves out.
    /// </summary>
    private static W.Component[] E5UniformTail(out int width, out int height)
    {
        (width, height) = (160, 128);
        var comps = W.Components(width, height, 3, 1, 1, E1Quant);
        foreach (var c in comps)
            for (var m = 40; m < 320; m++)
            {
                var block = new short[64];
                block[0] = 40;
                c.Blocks[m / 20][m % 20] = block;
            }
        return comps;
    }

    // ------------------------------------------------------------ D.1.8, D.2.6

    /// <summary>
    /// ITU-T T.81, D.1.8, sentences 17, 19 and 20, and D.2.6, sentences 45 and 46 (the case of a segment that ends in left-out zero bytes):
    /// the final zero bits are not in the segment; when the decoder meets the marker after it, zero bits are fed until decoding is complete —
    /// the pointer stays before the marker, every further byte is a zero — and at a restart marker this begins anew. An arithmetic image of
    /// three components whose last 280 MCUs are one flat area, once without restart intervals and once in intervals of 64 MCUs: nothing reported
    /// damaged, the samples of the same coefficients coded with Huffman tables, and exactly those of the codec of the graphics library.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(64)]
    public void E5ArithmeticSegmentEndingInLeftOutZeros_FedAsZerosNotDamaged(int restartInterval)
    {
        var comps = E5UniformTail(out var width, out var height);
        var jpeg = W.Write(width, height, comps, E1Quant, null, restartInterval);
        Assert.NotEqual(0, jpeg[^3]);   // the segment ends without its zero bytes

        var reference = JpegDecoder.Decode(W.Baseline(width, height, comps, E1Quant, withTables: true));
        Assert.False(reference.Damaged);

        // the arithmetic data are whole: the codec of the graphics library reads from them the samples of the Huffman coded image
        var codec = SkiaImageCodec.Instance.Decode(jpeg, "DCTDecode", long.MaxValue);
        Assert.True(codec is not null, "der Codec liest das Bild nicht");
        var (max, mean) = JpegDecoderTests.Compare(reference, codec.Value);
        Assert.True(max == 0, $"Codec: größter Unterschied {max}, Mittel {mean:0.000}");

        var image = JpegDecoder.Decode(jpeg);
        var differing = reference.Samples.Zip(image.Samples).Count(p => p.First != p.Second);
        Assert.True(!image.Damaged && differing == 0, $"beschädigt gemeldet: {image.Damaged}, abweichende Samples: {differing} von {image.Samples.Length}");
    }

    /// <summary>
    /// ITU-T T.81, D.1.8, sentences 17, 19 and 20 with a DNL segment (sentence 20: the convention guarantees that the decoder intercepts a DNL
    /// marker in time): an arithmetic sequential image (SOF9) with 0 lines in its frame header and its lines in a DNL segment right after the
    /// scan — the height is that of the DNL segment, the samples those of the image with the lines in its header, nothing reported damaged.
    /// </summary>
    [Fact]
    public void E5ArithmeticScanEndedByADnlMarker_HeightFromItNotDamaged()
    {
        var comps = W.Components(61, 37, 3, 2, 2, E1Quant);
        var jpeg = W.Write(61, 37, comps, E1Quant);
        var reference = JpegDecoder.Decode(jpeg);
        Assert.False(reference.Damaged);
        var sof = E1Segments(jpeg).Single(s => s.Marker == 0xC9).Start;
        var withDnl = (byte[])[.. jpeg[..^2], .. E3Segment(0xDC, 0, 37), 0xFF, 0xD9];
        (withDnl[sof + 5], withDnl[sof + 6]) = (0, 0);
        var image = JpegDecoder.Decode(withDnl);
        Assert.Equal((61, 37), (image.Width, image.Height));
        Assert.False(image.Damaged);
        Assert.Equal(reference.Samples, image.Samples);
    }

    /// <summary>
    /// ITU-T T.81, D.2.6, sentences 22, 42 and 44 (Figures D.20, D.21): Byte_in passes over the zero byte stuffed after every X'FF' byte and puts
    /// X'FF' into the C-register; a X'FF' followed by anything else is the marker after the segment. Decisions of one statistics bin coded by the
    /// test writer's coder into bytes that carry X'FF' 00 (searched for over several sequences): the binary decoder gets back every decision
    /// from them, ended by the marker X'FFD9'.
    /// </summary>
    [Fact]
    public void E5StuffedFfInAnArithmeticSegment_ReadAsFf()
    {
        var found = 0;
        for (var seed = 0; seed < 400 && found < 3; seed++)
        {
            var rng = new Random(seed);
            var decisions = new byte[600];
            for (var i = 0; i < decisions.Length; i++) decisions[i] = (byte)(rng.Next(100) < 8 + seed % 40 ? 1 : 0);
            var coder = new W.Coder();
            var stats = new byte[1];
            foreach (var d in decisions) coder.Code(stats, 0, d);
            var coded = coder.Flush();
            var stuffed = coded.AsSpan().IndexOf([(byte)0xFF, (byte)0x00]);
            if (stuffed < 0 || stuffed >= coded.Length - 2) continue;
            for (var i = 0; i < coded.Length; i++)
                if (coded[i] == 0xFF) Assert.Equal(0, coded[i + 1]);   // every X'FF' of the data carries its stuffed zero
            Assert.Equal(decisions, JpegArithmetic.DecisionsOfOneBin([.. coded, 0xFF, 0xD9], decisions.Length));
            found++;
        }
        Assert.True(found >= 3, $"nur {found} Folgen mit X'FF' 00 gefunden");
    }

    /// <summary>
    /// ITU-T T.81, B.1.1.2 and F.1.2.3 (D.2.6 for arithmetic coding): fill bytes X'FF' stand only before a marker, so X'FF' X'FF' 00 in a
    /// segment is no data an encoder writes. It is read as one stuffed X'FF' — the samples stay those of the image without the extra byte —
    /// and the image is reported as damaged (S-A A327), with Huffman and with arithmetic coding (docs/FEHLERGEDAECHTNIS.md, No. 1521).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void E5FillByteBeforeAStuffedZero_ReadAsOneStuffedFfAndReportedDamaged(bool arithmetic)
    {
        var quant = new[] { W.Quant(4) };
        var comps = W.Components(64, 64, 1, 1, 1, quant);
        var jpeg = arithmetic ? W.Write(64, 64, comps, quant) : W.Baseline(64, 64, comps, quant, withTables: true);
        var sos = jpeg.AsSpan().IndexOf([(byte)0xFF, (byte)0xDA]);
        var data = sos + 2 + (jpeg[sos + 2] << 8 | jpeg[sos + 3]);
        var stuffed = jpeg.AsSpan(data).IndexOf([(byte)0xFF, (byte)0x00]);
        Assert.True(stuffed >= 0, "keine Folge X'FF' 00 in den Daten");
        byte[] bad = [.. jpeg[..(data + stuffed)], 0xFF, .. jpeg[(data + stuffed)..]];
        var reference = JpegDecoder.Decode(jpeg);
        var image = JpegDecoder.Decode(bad);
        Assert.False(reference.Damaged);
        Assert.True(image.Damaged);
        Assert.Equal(reference.Samples, image.Samples);
    }
}
