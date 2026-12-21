using PdfKnead.Core.Pdf.Filters.Jpeg;
using PdfKnead.Rendering;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list e2: ITU-T T.81, A.2 (the order of the components in a scan) and Annex C (the Huffman tables) on the side of
/// writing — what the codec of the graphics library writes for PDF-Knead (compressing, cropping, exporting) — written from the sentences of
/// the standard. The checks read the bytes of the JPEG themselves, independently of the decoder.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    /// <summary>
    /// JPEGs of the codec as PDF-Knead writes them: grey and colour, flat areas, edges and noise (so that long and short codes are used), at
    /// the qualities the program uses.
    /// </summary>
    private static IEnumerable<(string Name, byte[] Jpeg)> E2CodecJpegs()
    {
        foreach (var components in new[] { 1, 3 })
            foreach (var quality in new[] { 50, 90, 98 })
            {
                const int width = 67, height = 45;
                var rng = new Random(components * 100 + quality);
                var samples = new byte[width * height * components];
                for (var y = 0; y < height; y++)
                    for (var x = 0; x < width; x++)
                        for (var c = 0; c < components; c++)
                            samples[(y * width + x) * components + c] = x < 20 ? (byte)(c * 70 + 30)
                                : x < 40 ? (byte)(((x / 3 + y / 5) % 2) * 200 + c * 20)
                                : (byte)rng.Next(256);
                var jpeg = SkiaImageCodec.Instance.EncodeJpeg(width, height, components, samples, quality);
                Assert.NotNull(jpeg);
                yield return ($"{components} Komponenten, Qualität {quality}", jpeg);
            }
    }

    /// <summary>All marker segments of a JPEG with their content (the bytes after the length field), the entropy-coded data passed over.</summary>
    private static List<(byte Marker, byte[] Content)> E2Segments(byte[] jpeg)
    {
        Assert.Equal([0xFF, 0xD8], jpeg[..2]);
        var list = new List<(byte, byte[])>();
        for (var at = 2; at + 1 < jpeg.Length;)
        {
            Assert.Equal(0xFF, jpeg[at]);
            var marker = jpeg[at + 1];
            if (marker == 0xFF)
            {
                at++;
                continue;
            }
            if (marker == 0xD9)
            {
                list.Add((marker, []));
                break;
            }
            if (marker is >= 0xD0 and <= 0xD7)
            {
                at += 2;
                continue;
            }
            var length = jpeg[at + 2] << 8 | jpeg[at + 3];
            list.Add((marker, jpeg[(at + 4)..(at + 2 + length)]));
            at += 2 + length;
            if (marker != 0xDA) continue;
            // the entropy-coded data: up to the next marker other than a stuffed zero or a restart marker
            while (at + 1 < jpeg.Length && !(jpeg[at] == 0xFF && jpeg[at + 1] is not (0x00 or 0xFF or >= 0xD0 and <= 0xD7))) at++;
        }
        return list;
    }

    // ------------------------------------------------------------ ITU-T T.81, A.2

    /// <summary>
    /// ITU-T T.81, A.2, sentence 6: the components of a scan stand in the order of the frame header. In every JPEG of the codec with three
    /// components each scan header names its components by identifiers that follow each other as in the frame header (the decoder finds a
    /// component by its identifier and would read another order without notice, S-A A94).
    /// </summary>
    [Fact]
    public void E2CodecScan_ComponentsInTheOrderOfTheFrameHeader()
    {
        foreach (var (name, jpeg) in E2CodecJpegs())
        {
            var segments = E2Segments(jpeg);
            var frame = segments.Single(s => s.Marker is 0xC0 or 0xC1 or 0xC2).Content;
            var frameIds = Enumerable.Range(0, frame[5]).Select(i => (int)frame[6 + 3 * i]).ToList();
            var scans = segments.Where(s => s.Marker == 0xDA).ToList();
            Assert.NotEmpty(scans);
            foreach (var (_, scan) in scans)
            {
                var ids = Enumerable.Range(0, scan[0]).Select(i => (int)scan[1 + 2 * i]).ToList();
                var positions = ids.Select(id => frameIds.IndexOf(id)).ToList();
                Assert.DoesNotContain(-1, positions);
                Assert.True(positions.SequenceEqual(positions.Order()), $"{name}: Scan nennt {string.Join(",", ids)}, Bildkopf {string.Join(",", frameIds)}");
            }
            Assert.False(JpegDecoder.Decode(jpeg).Damaged, name);
        }
    }

    // ------------------------------------------------------------ ITU-T T.81, Annex C

    /// <summary>
    /// ITU-T T.81, Annex C, sentences 6–10 and 13–16: a Huffman table is given by BITS (the number of codes of each length 1–16) and HUFFVAL;
    /// the codes follow from them by the procedures of Figures C.1 and C.2 (in order of length, counting up within a length, doubling to the
    /// next), and they are generated so that the code of all 1-bits of any length is reserved as a prefix. For every DHT table of every JPEG of
    /// the codec: at most 256 symbols, each code fits its length (the lists are those of a Huffman code), and no code consists of 1-bits only.
    /// </summary>
    [Fact]
    public void E2CodecHuffmanTables_NoCodeOfOnlyOneBits()
    {
        foreach (var (name, jpeg) in E2CodecJpegs())
        {
            var tables = 0;
            foreach (var (_, content) in E2Segments(jpeg).Where(s => s.Marker == 0xC4))
                for (var at = 0; at < content.Length;)
                {
                    var bits = content[(at + 1)..(at + 17)];
                    var total = bits.Sum(b => b);
                    Assert.InRange(total, 1, 256);
                    // Figure C.1 (HUFFSIZE) and Figure C.2 (HUFFCODE)
                    var sizes = Enumerable.Range(1, 16).SelectMany(l => Enumerable.Repeat(l, bits[l - 1])).ToList();
                    int code = 0, size = sizes[0];
                    foreach (var length in sizes)
                    {
                        while (size < length)
                        {
                            code <<= 1;
                            size++;
                        }
                        Assert.True(code < 1 << length, $"{name}: Code {code} passt nicht in {length} Bit");
                        Assert.True(code != (1 << length) - 1, $"{name}: Code aus lauter 1-Bits der Länge {length} (Tabelle {content[at]:X2})");
                        code++;
                    }
                    tables++;
                    at += 17 + total;
                }
            Assert.True(tables >= 2, name);
        }
    }
}
