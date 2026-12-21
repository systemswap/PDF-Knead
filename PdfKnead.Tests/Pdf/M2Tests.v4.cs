using System.Buffers.Binary;
using System.Text;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Localization;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Scanning;
using PdfKnead.Core.Scanning.Escl;
using PdfKnead.Core.Scanning.Wia;
using PdfKnead.Rendering;
using PdfKnead.Services;
using static PdfKnead.Tests.Pdf.TestPdf;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package v4 (the missing proofs of the review of ISO/IEC 15948, clauses 12 and 13): tests written from the sentences
/// of the standard — damaged and oversized pictures are refused with a reason, a scanned page with an unknown critical chunk says why, suggested
/// palettes, histograms and background colours change no pixel and no opacity, samples of a depth between the allowed ones are scaled up by the
/// linear equation, and page images say the gamma of their rendering beside the profile. The helpers carry the prefix V4; the PNG format check
/// and the export helpers are those of package a7.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers (v4)

    private static readonly byte[] V4Signature = [137, 80, 78, 71, 13, 10, 26, 10];

    /// <summary>A chunk: length, type, data and CRC.</summary>
    private static byte[] V4Chunk(string type, byte[] body)
    {
        var bytes = new byte[12 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)body.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(bytes, 4);
        body.CopyTo(bytes, 8);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8 + body.Length), Crc32.Update(Crc32.Update(0xFFFFFFFF, bytes.AsSpan(4, 4)), body) ^ 0xFFFFFFFF);
        return bytes;
    }

    /// <summary>
    /// A PNG of <paramref name="depth"/> bits and the colour type, every row with filter type 0 (<paramref name="samples"/> without filter
    /// bytes, rows of whole bytes); <paramref name="beforeData"/> stand between IHDR and IDAT. <paramref name="zlib"/> replaces the image data
    /// (to damage them).
    /// </summary>
    private static byte[] V4Png(int width, int height, int depth, int colourType, byte[] samples, byte[][] beforeData, byte[]? zlib = null)
    {
        var header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)height);
        (header[8], header[9]) = ((byte)depth, (byte)colourType);
        return [.. V4Signature, .. V4Chunk("IHDR", header), .. beforeData.SelectMany(c => c), .. V4Chunk("IDAT", zlib ?? V4Zlib(width, height, samples)),
            .. V4Chunk("IEND", [])];
    }

    /// <summary>The zlib datastream of the rows of <paramref name="samples"/>, each behind a filter byte 0.</summary>
    private static byte[] V4Zlib(int width, int height, byte[] samples)
    {
        var rowBytes = samples.Length / height;
        var raw = new byte[height * (rowBytes + 1)];
        for (var y = 0; y < height; y++) samples.AsSpan(y * rowBytes, rowBytes).CopyTo(raw.AsSpan(y * (rowBytes + 1) + 1));
        return Flate.Encode(raw);
    }

    /// <summary>The chunks of a PNG file in their order: type and data.</summary>
    private static List<(string Type, byte[] Body)> V4Chunks(byte[] file)
    {
        var list = new List<(string, byte[])>();
        for (var at = 8; at + 12 <= file.Length;)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
            list.Add((Encoding.ASCII.GetString(file, at + 4, 4), file[(at + 8)..(at + 8 + length)]));
            at += 12 + length;
        }
        return list;
    }

    /// <summary>An image file as „Bild einfügen“, „Bild ersetzen“ and the signature image load it: the image and the reason of a refusal.</summary>
    private static (RgbaImage? Image, string? Refusal) V4Load(byte[] png)
    {
        var folder = Directory.CreateTempSubdirectory("pdfk-m2-v4-");
        try
        {
            var file = Path.Combine(folder.FullName, "Bild.png");
            File.WriteAllBytes(file, png);
            var image = ImageLoader.Load(file, ImageLoader.MaxPictureSide, out var refusal);
            return (image, refusal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>A text of the user interface in German and, where there is one, in English (another test may switch the language meanwhile).</summary>
    private static string[] V4Texts(string german) => Tr.TryEnglish(german, out var english) ? [german, english] : [german];

    private const string V4UnknownData = "Das Bild enthält unbekannte Daten und lässt sich nicht sicher anzeigen.";

    /// <summary>Samples that compress badly (a fixed pseudo-random sequence), so that a cut through the zlib datastream cuts through the rows.</summary>
    private static byte[] V4Noise(int count)
    {
        var bytes = new byte[count];
        var state = 0x2545F491u;
        for (var i = 0; i < count; i++)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            bytes[i] = (byte)state;
        }
        return bytes;
    }

    /// <summary>
    /// An sPLT chunk (ISO/IEC 15948, 11.3.5.4): the name, a null separator, the sample depth (8 or 16) and the entries — red, green, blue and alpha
    /// at that depth and a frequency of two bytes, in decreasing order of frequency.
    /// </summary>
    private static byte[] V4SuggestedPalette(string name, int depth, int entries)
    {
        var body = new List<byte>(Encoding.Latin1.GetBytes(name)) { 0, (byte)depth };
        for (var i = 0; i < entries; i++)
        {
            foreach (var v in new[] { (byte)(i * 7), (byte)(i * 13), (byte)(i * 29), (byte)(255 - i % 256) })
            {
                if (depth == 16) body.Add(v);   // v · 257 at 16 bits: the same byte twice
                body.Add(v);
            }
            var frequency = entries - i;
            body.Add((byte)(frequency >> 8));
            body.Add((byte)frequency);
        }
        return V4Chunk("sPLT", [.. body]);
    }

    // ------------------------------------------------------------ 13.2: error handling of the picture loader

    /// <summary>
    /// ISO/IEC 15948, 13.2, sentences 35–40 (reader, way „Bild einfügen“, „Bild ersetzen“ and the signature image; the condition met): an
    /// unexpected end of the stream and a wrong check value show a corrupted datastream; a decoder that takes this as fatal fails and tells
    /// the user, one that does not warns the user and goes on. A picture whose image data end in the middle of the zlib datastream (IEND
    /// follows) and one whose Adler-32 sum at the end of the image data is wrong are refused with a reason for the user, which is not the one
    /// of an unknown chunk; the same picture undamaged is read with its pixels and no reason.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void V4_DamagedImageData_InsertedPicture_RefusedWithAReason(bool wrongSum)
    {
        const int Side = 16;
        var samples = V4Noise(Side * Side * 3);
        var zlib = V4Zlib(Side, Side, samples);
        var (image, none) = V4Load(V4Png(Side, Side, 8, 2, samples, []));
        Assert.NotNull(image);
        Assert.Null(none);
        Assert.Equal(samples, image.Pixels.Where((_, i) => i % 4 != 3).ToArray());

        var damagedData = wrongSum ? zlib.ToArray() : zlib[..(zlib.Length / 2)];
        if (wrongSum) damagedData[^1] ^= 0xFF;
        var file = V4Png(Side, Side, 8, 2, samples, [], damagedData);
        var name = wrongSum ? "falsche Adler-32-Summe" : "mitten im zlib-Strom abgeschnitten";
        Assert.True(PngDecoder.Decode(file).Damaged, $"{name}: die Probe ist nicht beschädigt");
        var (damaged, refusal) = V4Load(file);
        Assert.True(damaged is null, $"{name}: das beschädigte Bild wurde angenommen (Grund: {refusal ?? "keiner"})");
        Assert.False(string.IsNullOrWhiteSpace(refusal), $"{name}: ohne Grund abgelehnt");
        Assert.DoesNotContain(refusal!, V4Texts(V4UnknownData));
    }

    /// <summary>
    /// ISO/IEC 15948, 13.2, sentences 12–14 (reader, way „Bild einfügen“, „Bild ersetzen“ and the signature image; the condition met and not
    /// met): a decoder recovers where it can, otherwise fails gracefully, and gives helpful messages describing the error. A picture whose
    /// header names more pixels than the loader decodes at once (<see cref="ImageLoader.MaxPixels"/>, 2^27) without image data for them is
    /// refused with a reason of its own — not the reason of an unknown chunk, and not silently with the general message of an unreadable
    /// image; one of exactly 2^27 pixels with a few image data is not refused for its size.
    /// </summary>
    [Fact]
    public void V4_PictureAboveThePixelBound_RefusedWithItsSizeAsTheReason()
    {
        var few = Flate.Encode(new byte[16]);
        Assert.True(16384L * 8193 > ImageLoader.MaxPixels);
        Assert.Equal(ImageLoader.MaxPixels, 16384L * 8192);
        var (image, refusal) = V4Load(V4Png(16384, 8193, 8, 6, [], [], few));
        var (_, atRefusal) = V4Load(V4Png(16384, 8192, 8, 0, [], [], few));

        Assert.Null(image);
        Assert.False(string.IsNullOrWhiteSpace(refusal), "zu groß: ohne Grund abgelehnt (der Benutzer liest nur, dass sich das Bild nicht lesen lässt)");
        Assert.DoesNotContain(refusal!, V4Texts(V4UnknownData));
        Assert.NotEqual(refusal, atRefusal);
    }

    // ------------------------------------------------------------ 13.5: an unknown critical chunk on a scanned page

    /// <summary>An 8 × 8 true colour page of 8 bits with <paramref name="chunk"/> before the image data.</summary>
    private static byte[] V4ScannedPng(byte[]? chunk)
    {
        var samples = new byte[8 * 8 * 3];
        for (var i = 0; i < samples.Length; i++) samples[i] = (byte)(i * 5);
        return V4Png(8, 8, 8, 2, samples, chunk is null ? [] : [chunk]);
    }

    /// <summary>
    /// ISO/IEC 15948, 13.5, sentence 4 (reader, way „Scannen“; the condition met): a decoder that meets a chunk of an unknown type whose
    /// ancillary bit is 0 tells the user that the image holds information it cannot safely interpret. A scanner page with the unknown
    /// critical chunk „CRIT“ before the image data is refused over eSCL (media type image/png) and over WIA with that reason — the same text
    /// as when such a picture is inserted — not with the reason of a damaged page or of an unknown format.
    /// </summary>
    [Fact]
    public void V4_UnknownCriticalChunk_ScannedPage_TellsTheUserAsInsertingDoes()
    {
        var file = V4ScannedPng(V4Chunk("CRIT", [1, 2, 3]));
        var (inserted, reason) = V4Load(file);
        Assert.Null(inserted);
        Assert.Contains(reason!, V4Texts(V4UnknownData));
        var escl = Assert.ThrowsAny<ScanException>(() => EsclImage.Decode(file, "image/png", 300)).Message;
        var wia = Assert.ThrowsAny<ScanException>(() => WiaImage.Decode(new ArrayPageData(file), 300, false)).Message;
        Assert.True(V4Texts(V4UnknownData).Contains(escl) && V4Texts(V4UnknownData).Contains(wia), $"eSCL: „{escl}“; WIA: „{wia}“");
    }

    /// <summary>
    /// ISO/IEC 15948, 13.5, sentences 5 and 6 (reader, way „Scannen“; the reserved bit set): a decoder does not flag an error for the reserved
    /// bit (bit 5 of the third byte of the type) set to 1, and treats such a chunk as any other unknown chunk. A scanner page with the ancillary
    /// chunk „crit“ (reserved bit 1) is taken over eSCL and over WIA with the pixels of the page without it; one with the critical chunk „CRiT“
    /// (reserved bit 1) is refused with the reason of any unknown critical chunk.
    /// </summary>
    [Fact]
    public void V4_ReservedBitSet_ScannedPage_NoErrorForIt_CriticalStillUnknown()
    {
        var plain = V4ScannedPng(null);
        var ancillary = V4ScannedPng(V4Chunk("crit", [1, 2, 3]));
        Assert.Equal(EsclImage.Decode(plain, "image/png", 300).Pixels, EsclImage.Decode(ancillary, "image/png", 300).Pixels);
        Assert.Equal(WiaImage.Decode(new ArrayPageData(plain), 300, false).Pixels, WiaImage.Decode(new ArrayPageData(ancillary), 300, false).Pixels);

        var critical = V4ScannedPng(V4Chunk("CRiT", [1, 2, 3]));
        var escl = Assert.ThrowsAny<ScanException>(() => EsclImage.Decode(critical, "image/png", 300)).Message;
        var wia = Assert.ThrowsAny<ScanException>(() => WiaImage.Decode(new ArrayPageData(critical), 300, false)).Message;
        Assert.True(V4Texts(V4UnknownData).Contains(escl) && V4Texts(V4UnknownData).Contains(wia), $"eSCL: „{escl}“; WIA: „{wia}“");
    }

    // ------------------------------------------------------------ 12.6, 13.17: suggested palettes and histograms

    /// <summary>
    /// ISO/IEC 15948, 12.6, sentences 18–23 and 25–27 (reader): sPLT may stand in a datastream of every colour type, several of them with
    /// different names, with more than 256 entries, at a sample depth of 8 or 16; a decoder may choose one. PDF-Knead shows the image in true
    /// colour and uses none: grey, grey with alpha, palette, true colour and true colour with alpha, each with an sPLT of depth 8, one of depth
    /// 16, one of 300 entries and two of different names, read through the PNG reader and through the picture loader with exactly the pixels of
    /// the same file without them.
    /// </summary>
    [Fact]
    public void V4_SuggestedPalettesInSplt_PassedOver_PixelsAsWithout()
    {
        byte[] plte = [255, 0, 0, 0, 255, 0, 0, 0, 255, 90, 90, 90];
        var images = new (int Type, int Channels, byte[][] Before)[]
        {
            (0, 1, []), (4, 2, []), (3, 1, [V4Chunk("PLTE", plte)]), (2, 3, []), (6, 4, []),
        };
        byte[][][] palettes =
        [
            [V4SuggestedPalette("Vorschlag acht", 8, 3)],
            [V4SuggestedPalette("Vorschlag sechzehn", 16, 2)],
            [V4SuggestedPalette("Vorschlag gross", 8, 300)],
            [V4SuggestedPalette("Vorschlag eins", 8, 4), V4SuggestedPalette("Vorschlag zwei", 16, 5)],
        ];
        foreach (var (type, channels, before) in images)
        {
            var samples = Enumerable.Range(0, 4 * 2 * channels).Select(i => type == 3 ? (byte)(i % 4) : (byte)(i * 31 + 7)).ToArray();
            var plain = V4Png(4, 2, 8, type, samples, before);
            var expected = PngDecoder.Decode(plain).Pixels;
            var loaded = V4Load(plain).Image;
            Assert.NotNull(loaded);
            Assert.Equal(expected, loaded.Pixels);
            foreach (var palette in palettes)
            {
                var file = V4Png(4, 2, 8, type, samples, [.. before, .. palette]);
                Assert.Equal(expected, PngDecoder.Decode(file).Pixels);
                var (image, refusal) = V4Load(file);
                Assert.True(image is not null, $"Farbart {type}: mit sPLT nicht geladen ({refusal})");
                Assert.Equal(expected, image.Pixels);
            }
        }
    }

    /// <summary>
    /// ISO/IEC 15948, 13.17, sentences 1–22 (reader): a viewer on indexed-colour hardware may use a suggested palette (sPLT, PLTE beside true
    /// colour) and the frequencies of hIST, adapt it to tRNS and to its background, or ignore it. PDF-Knead shows every image in true colour: a
    /// palette image with hIST and sPLT, a true colour image with alpha with PLTE and bKGD, a true colour image with PLTE and sPLT, and a
    /// palette image with tRNS and sPLT read with exactly the pixels of the same files without these chunks (the palette image with its tRNS).
    /// </summary>
    [Fact]
    public void V4_HistogramAndSuggestedPalettes_PassedOver_PixelsAsWithout()
    {
        byte[] plte = [255, 0, 0, 0, 255, 0, 0, 0, 255, 90, 90, 90];
        byte[] indices = [0, 1, 2, 3, 3, 2, 1, 0];
        var rgba = Enumerable.Range(0, 4 * 2 * 4).Select(i => (byte)(i * 29 + 3)).ToArray();
        var rgb = Enumerable.Range(0, 4 * 2 * 3).Select(i => (byte)(i * 41 + 11)).ToArray();
        byte[] histogram = [0, 2, 0, 2, 0, 2, 0, 2];
        byte[] background = [0, 90, 0, 90, 0, 90];
        var transparency = V4Chunk("tRNS", [255, 0, 128]);
        var cases = new (string Name, int Type, byte[] Samples, byte[][] Plain, byte[][] With)[]
        {
            ("Palette mit hIST und sPLT", 3, indices, [V4Chunk("PLTE", plte)],
                [V4Chunk("PLTE", plte), V4Chunk("hIST", histogram), V4SuggestedPalette("Vorschlag", 8, 3)]),
            ("Echtfarbe mit Alpha, PLTE und bKGD", 6, rgba, [], [V4Chunk("PLTE", plte), V4Chunk("bKGD", background)]),
            ("Echtfarbe mit PLTE und sPLT", 2, rgb, [], [V4Chunk("PLTE", plte), V4SuggestedPalette("Vorschlag", 16, 2)]),
            ("Palette mit tRNS und sPLT", 3, indices, [V4Chunk("PLTE", plte), transparency],
                [V4Chunk("PLTE", plte), transparency, V4SuggestedPalette("Vorschlag", 8, 4)]),
        };
        foreach (var (name, type, samples, plain, with) in cases)
            Assert.True(PngDecoder.Decode(V4Png(4, 2, 8, type, samples, plain)).Pixels.SequenceEqual(PngDecoder.Decode(V4Png(4, 2, 8, type, samples, with)).Pixels),
                $"{name}: andere Pixel");
    }

    // ------------------------------------------------------------ 13.15: background colour

    /// <summary>
    /// ISO/IEC 15948, 13.15, sentences 1–10 (reader, way „Bild einfügen“ and „Bild ersetzen“): a viewer that has a background of its own
    /// ignores bKGD; the background colour is never transparent, also where it matches the colour of tRNS or names a palette entry tRNS
    /// makes transparent, and it is no layer between the image and another background. Grey, true colour and palette pictures with tRNS and a
    /// bKGD of the same colour as tRNS, and of another colour, are read with the pixels of the same picture without bKGD — the pixels of the
    /// tRNS colour transparent, the others opaque — and become an image object with the same colours and the same soft mask.
    /// </summary>
    [Fact]
    public void V4_BackgroundColour_NeverTransparent_PictureKeepsTheMaskOfItsTrns()
    {
        static byte[] U16s(params int[] values) => [.. values.SelectMany(v => new[] { (byte)(v >> 8), (byte)v })];
        byte[] plte = [10, 20, 30, 200, 100, 50, 0, 0, 0];
        var cases = new (string Name, int Type, byte[] Samples, byte[][] Plain, byte[] Same, byte[] Other, byte[] Alpha)[]
        {
            ("Grau", 0, [0, 10, 200, 10], [V4Chunk("tRNS", U16s(10))], U16s(10), U16s(200), [255, 0, 255, 0]),
            ("Echtfarbe", 2, [10, 20, 30, 200, 100, 50, 10, 20, 30, 0, 0, 0], [V4Chunk("tRNS", U16s(10, 20, 30))], U16s(10, 20, 30), U16s(200, 100, 50),
                [0, 255, 0, 255]),
            ("Palette", 3, [0, 1, 0, 2], [V4Chunk("PLTE", plte), V4Chunk("tRNS", [0])], [0], [1], [0, 255, 0, 255]),
        };
        foreach (var (name, type, samples, plain, same, other, alpha) in cases)
        {
            var (reference, _) = V4Load(V4Png(4, 1, 8, type, samples, plain));
            Assert.NotNull(reference);
            Assert.Equal(alpha, reference.Pixels.Where((_, i) => i % 4 == 3).ToArray());
            var referenceStream = ElementAppearance.ImageStream(reference);
            foreach (var background in new[] { same, other })
            {
                var file = V4Png(4, 1, 8, type, samples, [.. plain, V4Chunk("bKGD", background)]);
                Assert.Equal(reference.Pixels, PngDecoder.Decode(file).Pixels);
                var (image, refusal) = V4Load(file);
                Assert.True(image is not null, $"{name}: mit bKGD nicht geladen ({refusal})");
                Assert.Equal(reference.Pixels, image.Pixels);
                var stream = ElementAppearance.ImageStream(image);
                Assert.Equal(referenceStream.RawData, stream.RawData);
                var mask = stream.Dictionary.Get(PdfName.Get("SMask")) as PdfStream;
                Assert.True(mask is not null, $"{name}: ohne weiche Maske");
                Assert.Equal(alpha, mask.RawData);
            }
        }
    }

    // ------------------------------------------------------------ 12.5: sample depth scaling

    /// <summary>
    /// ISO/IEC 15948, 12.5, sentences 3–7 and 10–13 (writer, „Bild speichern“): samples of a depth PNG does not hold are scaled up, most
    /// accurately by the linear equation output = floor(input · MAXOUTSAMPLE / MAXINSAMPLE + 0.5); left bit replication is only close to it.
    /// Grey images of 3, 5, 6 and 7 bits holding every value from 0 to 2^b − 1, saved without and with a soft mask of 8 bits, store every
    /// value as the linear equation gives it at 8 bits (0 black, 2^b − 1 white), and the widening of such samples for writing a PDF gives the
    /// same values.
    /// </summary>
    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void V4GreyOfADepthBetweenTheAllowed_SavedByTheLinearEquation(int bits)
    {
        var max = (1 << bits) - 1;
        var values = Enumerable.Range(0, max + 1).ToArray();
        var mask = values.Select(v => (byte)(v * 255 / max / 2 + 64)).ToArray();
        foreach (var withMask in new[] { false, true })
        {
            var png = A7Conforming(A7Export(A7OneImage(A7Image(values.Length, 1, bits, N("DeviceGray")), A7Packed(values, bits), withMask ? mask : null)).Data);
            Assert.Equal(withMask ? 4 : 0, png.ColourType == 3 ? 0 : png.ColourType);
            foreach (var v in values)
            {
                var (r, g, b) = png.Colour(0, v);
                Assert.Equal((r, r), (g, b));
                var linear = (int)Math.Floor(v * 255.0 / max + 0.5);
                Assert.True(linear == r, $"{bits} Bit, Maske {withMask}: Wert {v} als {r} gespeichert, die lineare Gleichung gibt {linear}");
            }
        }
        foreach (var v in values) Assert.Equal((int)Math.Floor(v * 255.0 / max + 0.5), ImageDepth.Widen(v, bits, indexed: false));
    }

    /// <summary>
    /// ISO/IEC 15948, 12.5, sentences 3–7 and 10–13 (writer, „Bild speichern“): the soft mask is a grey image as well, and its samples become the
    /// alpha samples of the PNG. Soft masks of 3, 5, 6 and 7 bits holding every value from 0 to 2^b − 1 over a grey image of 8 bits are saved
    /// with every alpha sample as the linear equation gives it at 8 bits (0 transparent, 2^b − 1 opaque).
    /// </summary>
    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void V4SoftMaskOfADepthBetweenTheAllowed_OpacitySavedByTheLinearEquation(int bits)
    {
        var max = (1 << bits) - 1;
        var values = Enumerable.Range(0, max + 1).ToArray();
        var pdf = new TestPdf();
        var image = FlateStream([.. values.Select(v => (byte)(v * 3))], A7Image(values.Length, 1, 8, N("DeviceGray")));
        image.Dictionary.Set(N("SMask"), Ref(pdf.Add(FlateStream(A7Packed(values, bits), A7Image(values.Length, 1, bits, N("DeviceGray"))))));
        var file = ImageInfoTests.OnePage($"q {values.Length} 0 0 1 100 100 cm /Im Do Q", [("Im", image)], pdf);
        var png = A7Conforming(A7Export(file).Data);
        Assert.Equal((8, 4), (png.Depth, png.ColourType));
        foreach (var v in values)
        {
            var alpha = png.Sample(0, v * 2 + 1);
            var linear = (int)Math.Floor(v * 255.0 / max + 0.5);
            Assert.True(linear == alpha, $"{bits} Bit: Deckkraft {v} als {alpha} gespeichert, die lineare Gleichung gibt {linear}");
        }
    }

    // ------------------------------------------------------------ 12.2: gamma of rendered pages

    private static readonly uint[] V4SrgbChromaticities = [31270, 32900, 64000, 33000, 30000, 60000, 15000, 6000];

    /// <summary>
    /// The gamma chunks of a page image: black and white (one bit) none; grey gAMA 45455 (1/2.2) without cHRM; colour gAMA 45455 and cHRM with
    /// the chromaticities of sRGB — gAMA, cHRM and iCCP before PLTE and before the image data.
    /// </summary>
    private static void V4AssertGammaOfThePage(byte[] file, string name)
    {
        var png = A7Conforming(file);
        var chunks = V4Chunks(file);
        var types = chunks.Select(c => c.Type).ToList();
        uint[] Values(string type)
        {
            var body = png.Body(type);
            Assert.True(body is not null, $"{name}: ohne {type}");
            return [.. Enumerable.Range(0, body.Length / 4).Select(i => BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(i * 4)))];
        }
        if (png is { ColourType: 0, Depth: 1 })
        {
            Assert.True(png.Body("gAMA") is null && png.Body("cHRM") is null, $"{name}: Schwarzweiß mit gAMA oder cHRM");
            return;
        }
        var colour = png.ColourType is 2 or 3 or 6;
        Assert.Equal([45455u], Values("gAMA"));
        Assert.True(png.Body("iCCP") is not null, $"{name}: ohne iCCP");
        if (colour) Assert.Equal(V4SrgbChromaticities, Values("cHRM"));
        else Assert.True(png.Body("cHRM") is null, $"{name}: Grau mit cHRM");
        var limit = types.IndexOf("PLTE") is >= 0 and var palette ? palette : types.IndexOf("IDAT");
        foreach (var type in new[] { "gAMA", "cHRM", "iCCP" })
            if (types.IndexOf(type) is >= 0 and var at) Assert.True(at < limit && at < types.IndexOf("IDAT"), $"{name}: {type} nicht vor PLTE und IDAT");
    }

    /// <summary>
    /// ISO/IEC 15948, 12.2, sentences 26–30 (writer, „Als Bild speichern“ of scanned pages and „Export als Bild“ of document pages): a renderer
    /// that writes the sample values it displays approximates the transfer function of the display by a power function and writes the
    /// reciprocal of its exponent into gAMA, so that a decoder reproduces what was shown. Pages are rendered in sRGB: scanned pages in grey,
    /// in colour of many colours and in colour of three colours (a palette image), and document pages of three colours, of grey only and of
    /// many colours, carry gAMA 45455 beside their profile and, in colour, cHRM with the chromaticities of sRGB, all before PLTE and the
    /// image data; a black and white page of one bit, written without a profile, carries neither (its two values look the same under any
    /// gamma).
    /// </summary>
    [Fact]
    public void V4PageImages_GammaOfTheRenderingBesideTheProfile_BeforePaletteAndData()
    {
        var folder = Directory.CreateTempSubdirectory("pdfk-m2-v4-").FullName;
        try
        {
            var blackWhite = new byte[40 * 20];
            for (var i = 0; i < blackWhite.Length; i++) blackWhite[i] = i % 7 < 3 ? (byte)0 : (byte)255;
            var grey = Enumerable.Range(0, 40 * 20).Select(i => (byte)(i % 40 * 6)).ToArray();
            var many = Enumerable.Range(0, 40 * 20).SelectMany(i => new[] { (byte)(i % 40 * 6), (byte)(i / 40 * 12), (byte)77 }).ToArray();
            var three = new byte[40 * 20 * 3];
            for (var i = 0; i < 40 * 20; i++) three[i * 3 + i % 3] = 200;
            ScannedImage[] scans =
            [
                new(40, 20, 1, 300, blackWhite, BlackWhite: true), new(40, 20, 1, 300, grey), new(40, 20, 3, 300, many), new(40, 20, 3, 300, three),
            ];
            var written = PageImageWriter.Write(scans.Length, i => scans[i], folder, "Scan", new PageImageSettings(PageImageFormat.Png));
            (int Depth, int Type)[] kinds = [(1, 0), (8, 0), (8, 2), (2, 3)];
            for (var i = 0; i < scans.Length; i++)
            {
                var data = File.ReadAllBytes(written[i]);
                Assert.Equal(kinds[i], ((int)data[24], (int)data[25]));
                V4AssertGammaOfThePage(data, $"Scan {i + 1}");
            }

            var pdf = new TestPdf();
            var picture = Ref(pdf.Add(FlateStream(many, A7Image(40, 20, 8, N("DeviceRGB")))));
            string[] contents = ["1 0 0 rg 0 0 40 50 re f 0 0 1 rg 40 0 30 50 re f", "0.5 g 0 0 50 50 re f", "q 100 0 0 50 0 0 cm /Im Do Q"];
            var pages = pdf.Add(new PdfDictionary());
            var kids = new List<PdfObject>();
            foreach (var content in contents)
            {
                var stream = pdf.Add(new PdfStream(new PdfDictionary(), Encoding.ASCII.GetBytes(content)));
                kids.Add(Ref(pdf.Add(Dict(("Type", N("Page")), ("Parent", Ref(pages)), ("Contents", Ref(stream)), ("MediaBox", Box(0, 0, 100, 50)),
                    ("Resources", Dict(("XObject", Dict(("Im", picture)))))))));
            }
            pdf.Replace(pages, Dict(("Type", N("Pages")), ("Kids", new PdfArray(kids)), ("Count", PdfInteger.Of(kids.Count))));
            pdf.RootNumber = pdf.Add(Dict(("Type", N("Catalog")), ("Pages", Ref(pages))));
            using var doc = PdfDocument.Open(pdf.Build());
            var exported = RasterExport.WriteImages(PageItem.From(doc), folder, "Seite", new PageImageSettings(PageImageFormat.Png, Dpi: 72));
            Assert.Equal(3, exported.Count);
            for (var i = 0; i < exported.Count; i++)
            {
                var data = File.ReadAllBytes(exported[i]);
                Assert.Contains((int)data[25], new[] { 2, 3 });
                V4AssertGammaOfThePage(data, $"Seite {i + 1}");
            }
            Assert.Equal(3, File.ReadAllBytes(exported[0])[25]);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
