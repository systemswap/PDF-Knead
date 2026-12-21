using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Security;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Rendering;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, the ways that write: the repairs of image data on writing (S-A A14, S-A A75, S-A A76) and the wrapper round a bare
/// JPEG 2000 codestream run in every full write of the one writer without PDF/A (<see cref="PdfWriter"/>, <c>ImageDataConformance.Repair</c>),
/// so on every way that writes the whole document, not only on „Speichern“ (docs/FEHLERGEDAECHTNIS.md, No. 1559).
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// The ways that write the whole document through the one writer (docs/normabgleich/wege.md, column „Bild“: „schreibt“): saving, saving
    /// as PDF 2.0, the pages twice, merged behind a page of another file, compressed losslessly, flattened, cleaned up, redacted, with a text
    /// layer of the text recognition, with the settings of accessibility, protected with a password and unlocked again. Redacting and the
    /// text recognition write the document in memory with these options and go on with the copy (<see cref="InDocumentRedaction"/>);
    /// appending writes only what changed (<see cref="Fb_ImageData_Appended_StaysAsStored"/>).
    /// </summary>
    public static TheoryData<string> FbWritingWays =>
    [
        "Speichern", "Fassung", "Seiten", "Zusammenführen", "Komprimieren", "Flachlegen", "Bereinigen", "Schwärzen", "Texterkennung",
        "Barrierefreiheit", "Schützen", "Entsperren",
    ];

    /// <summary>The document <paramref name="pdf"/> written the way named (<see cref="FbWritingWays"/>) and the password that opens it.</summary>
    internal static (byte[] Saved, string? Password) FbWrite(byte[] pdf, string way)
    {
        using var doc = PdfDocument.Open(pdf);
        var protection = new PdfProtection("geheim", "Besitzer", PdfPermissions.All);
        byte[] Write(PdfDocument source, IReadOnlyList<PageItem> items, PdfSaveOptions options)
        {
            using var output = new MemoryStream();
            PdfWriter.Write(source, items, output, options);
            return output.ToArray();
        }

        var pages = PageItem.From(doc);
        switch (way)
        {
            case "Seiten":
                return (Write(doc, [.. pages, .. pages], new PdfSaveOptions()), null);
            case "Zusammenführen":
                using (var first = PdfDocument.Open(TestPdf.Simple(1).Build()))
                    return (Write(first, [.. PageItem.From(first), .. pages], new PdfSaveOptions()), null);
            case "Schützen":
                return (Write(doc, pages, new PdfSaveOptions { Protection = protection }), "geheim");
            case "Entsperren":
                using (var locked = PdfDocument.Open(Write(doc, pages, new PdfSaveOptions { Protection = protection }), "Besitzer"))
                    return (Write(locked, PageItem.From(locked), new PdfSaveOptions { KeepEncryption = false }), null);
        }
        var layer = new PdfStream(new PdfDictionary(), "BT 3 Tr ET"u8.ToArray());
        return (Write(doc, pages, way switch
        {
            "Speichern" => new PdfSaveOptions(),
            "Fassung" => new PdfSaveOptions { Version = PdfVersion.V20 },
            "Komprimieren" => new PdfSaveOptions { Compression = CompressionSettings.For(CompressionPreset.Lossless) },
            "Flachlegen" => new PdfSaveOptions { Flatten = true },
            "Bereinigen" => new PdfSaveOptions { Cleanup = CleanupItems.Metadata | CleanupItems.Scripts | CleanupItems.Thumbnails },
            "Schwärzen" => new PdfSaveOptions { ApplyRedactions = true },
            "Texterkennung" => new PdfSaveOptions
            {
                TextLayers = new Dictionary<int, PdfStream> { [0] = layer },
                ScopedCleanup = new CleanupScope(CleanupItems.InvisibleText, new HashSet<int> { 0 }),
            },
            "Barrierefreiheit" => new PdfSaveOptions { DocumentTitle = "Beispiel", DocumentLanguage = "de-DE" },
            _ => throw new ArgumentException(way),
        }), null);
    }

    /// <summary>
    /// A page of three images the display reads only with a tolerance: a JPEG with 16 bytes before its start, a bare JPEG 2000 codestream
    /// (RGB, 64 × 1), and the same codestream whose /Width and /Height are not those of its data (70 × 2).
    /// </summary>
    private static (byte[] Pdf, byte[] Jpeg, byte[] Codestream) FbRepairPage()
    {
        var samples = Enumerable.Range(0, 32 * 16 * 3).Select(i => (byte)(i * 7)).ToArray();
        var jpeg = SkiaImageCodec.Instance.EncodeJpeg(32, 16, 3, samples, 90)!;
        var codestream = F11Codestream(3, 0);
        PdfStream Image(int width, int height, string filter, byte[] data) => new(TestPdf.Dict(("Type", TestPdf.N("XObject")),
            ("Subtype", TestPdf.N("Image")), ("Width", PdfInteger.Of(width)), ("Height", PdfInteger.Of(height)), ("Filter", TestPdf.N(filter)),
            ("ColorSpace", TestPdf.N("DeviceRGB")), ("BitsPerComponent", PdfInteger.Of(8))), data);
        var pdf = TestPdf.Simple(1);
        var jp = pdf.Add(Image(32, 16, "DCTDecode", [.. Enumerable.Repeat((byte)0x20, 16), .. jpeg]));
        var bare = pdf.Add(Image(64, 1, "JPXDecode", codestream));
        var sized = pdf.Add(Image(70, 2, "JPXDecode", codestream));
        ((PdfDictionary)pdf.Get(5)).Set(PdfName.Resources, TestPdf.Dict(("XObject", TestPdf.Dict(("Jp", TestPdf.Ref(jp)), ("Bare", TestPdf.Ref(bare)),
            ("Sized", TestPdf.Ref(sized))))));
        pdf.Replace(4, TestPdf.FlateStream("q 64 0 0 32 20 20 cm /Jp Do Q q 128 0 0 8 20 80 cm /Bare Do Q q 128 0 0 8 20 120 cm /Sized Do Q"u8.ToArray()));
        return (pdf.Build(), jpeg, codestream);
    }

    /// <summary>The image <paramref name="name"/> of the last page of a written file: its data as stored and its size.</summary>
    private static (byte[] Data, long? Width, long? Height) FbImage(byte[] pdf, string? password, string name)
    {
        using var doc = PdfDocument.Open(pdf, password);
        var stream = (PdfStream)doc.Pages[^1].Resources!.GetDictionary(PdfName.Get("XObject"))!.Get(PdfName.Get(name))!;
        return (doc.GetRawStreamData(stream).ToArray(), stream.Dictionary.GetInteger(PdfName.Get("Width")),
            stream.Dictionary.GetInteger(PdfName.Get("Height")));
    }

    /// <summary>
    /// S-A A14, S-A A75, S-A A76 on every way that writes the whole document (<see cref="FbWritingWays"/>): the bytes before the start of the
    /// JPEG go and the JPEG stays as it is (ISO 32000-2, 7.4.8), the bare codestream gets the same JP2 wrapper as with „Speichern“ and stays
    /// unchanged inside it (7.4.9), and /Width and /Height of a JPEG 2000 image become the size of its data (ITU-T T.800, I.5.3.1;
    /// docs/FEHLERGEDAECHTNIS.md, No. 1559).
    /// </summary>
    [Theory]
    [MemberData(nameof(FbWritingWays))]
    public void Fb_ImageData_EveryWayOfWriting_RepairedAsWhenSaving(string way)
    {
        var (pdf, jpeg, codestream) = FbRepairPage();
        var (saved, password) = FbWrite(pdf, way);
        var (speichern, _) = FbWrite(pdf, "Speichern");
        Assert.Equal(jpeg, FbImage(saved, password, "Jp").Data);
        foreach (var name in new[] { "Bare", "Sized" })
        {
            var (data, width, height) = FbImage(saved, password, name);
            Assert.True(data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0, 0, 0, 12, 0x6A, 0x50, 0x20, 0x20]), $"{name}: keine JP2-Hülle");
            Assert.True(data.AsSpan().EndsWith(codestream), $"{name}: Codestrom verändert");
            Assert.Equal(FbImage(speichern, null, name).Data, data);
            Assert.Equal((64L, 1L), (width!.Value, height!.Value));
        }
    }

    /// <summary>
    /// The counter-case of <see cref="Fb_ImageData_EveryWayOfWriting_RepairedAsWhenSaving"/>: appending (an incremental update, as for a
    /// signature) writes only the objects that changed — the three images stay as stored, the bytes before the JPEG, the bare codestream and
    /// the size of the dictionary included.
    /// </summary>
    [Fact]
    public void Fb_ImageData_Appended_StaysAsStored()
    {
        var (pdf, jpeg, codestream) = FbRepairPage();
        using var doc = PdfDocument.Open(pdf);
        var update = new IncrementalUpdate(doc);
        update.Add(TestPdf.Dict(("Type", TestPdf.N("Beispiel"))));
        using var output = new MemoryStream();
        update.WriteTo(output);
        var appended = output.ToArray();
        Assert.Equal(pdf, appended[..pdf.Length]);
        Assert.Equal([.. Enumerable.Repeat((byte)0x20, 16), .. jpeg], FbImage(appended, null, "Jp").Data);
        foreach (var (name, size) in new[] { ("Bare", (64L, 1L)), ("Sized", (70L, 2L)) })
        {
            var (data, width, height) = FbImage(appended, null, name);
            Assert.Equal(codestream, data);
            Assert.Equal(size, (width!.Value, height!.Value));
        }
    }
}
