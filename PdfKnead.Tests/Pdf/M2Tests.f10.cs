using System.Buffers.Binary;
using System.Text;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Filters.Jpx;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Graphics.Icc;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list f10: ITU-T T.800, Annex I — the boxes of a JP2 file, their number, order and contents — written from the
/// sentences of the standard. The helpers of this file build JP2 and JPX files and codestream marker segments for the lists f10 to f17; the
/// codestreams come from the test encoder <see cref="JpxTests.AnnexG"/> (one sample per tile, coded after ITU-T T.800, Annex D).
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the lists f10 to f17

    private static byte[] F10U16(int v) => [(byte)(v >> 8), (byte)v];

    private static byte[] F10U32(long v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];

    private static byte[] F10Ascii(string s) => Encoding.ASCII.GetBytes(s);

    /// <summary>A box (ITU-T T.800, I.4): LBox, TBox, the contents.</summary>
    private static byte[] F10Box(string type, params byte[][] contents)
    {
        var body = contents.SelectMany(c => c).ToArray();
        return [.. F10U32(8 + body.Length), .. F10Ascii(type), .. body];
    }

    /// <summary>The JPEG 2000 Signature box (ITU-T T.800, I.5.1).</summary>
    private static readonly byte[] F10Signature = [0, 0, 0, 12, 0x6A, 0x50, 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A];

    /// <summary>A File Type box (ITU-T T.800, I.5.2): brand, minor version 0, the compatibility list.</summary>
    private static byte[] F10FileType(string brand, params string[] compatible) =>
        F10Box("ftyp", [F10Ascii(brand), F10U32(0), .. compatible.Select(F10Ascii)]);

    /// <summary>A JP2 file: signature, brand „jp2 “ with „jp2 “ in the list, then the boxes as given.</summary>
    private static byte[] F10Jp2File(params byte[][] boxes) => [.. F10Signature, .. F10FileType("jp2 ", "jp2 "), .. boxes.SelectMany(b => b)];

    /// <summary>A JPX file: signature, brand „jpx “ with „jpx “ in the list, then the boxes as given.</summary>
    private static byte[] F10JpxFile(params byte[][] boxes) => [.. F10Signature, .. F10FileType("jpx ", "jpx "), .. boxes.SelectMany(b => b)];

    /// <summary>An Image Header box (ITU-T T.800, I.5.3.1): HEIGHT, WIDTH, NC, BPC, C 7, UnkC 0, IPR.</summary>
    private static byte[] F10Ihdr(int width, int height, int components, int bpc, int ipr = 0) =>
        F10Box("ihdr", F10U32(height), F10U32(width), F10U16(components), [(byte)bpc, 7, 0, (byte)ipr]);

    /// <summary>The Image Header box of a codestream: size, number of components and depth from its SIZ (255 where the depths differ).</summary>
    private static byte[] F10IhdrOf(byte[] cs, int ipr = 0)
    {
        uint U32(int i) => BinaryPrimitives.ReadUInt32BigEndian(cs.AsSpan(i));
        var n = cs[40] << 8 | cs[41];
        int depth = cs[42];
        for (var i = 1; i < n; i++)
            if (cs[42 + 3 * i] != cs[42]) depth = 255;
        return F10Ihdr((int)(U32(8) - U32(16)), (int)(U32(12) - U32(20)), n, depth, ipr);
    }

    /// <summary>A Colour Specification box of the enumerated method (METH 1, PREC 0, APPROX as given), EnumCS and any parameters behind it.</summary>
    private static byte[] F10Enumerated(int space, int approx = 0, params byte[][] parameters) =>
        F10Box("colr", [[1, 0, (byte)approx], F10U32(space), .. parameters]);

    /// <summary>A Colour Specification box with METH, PREC and APPROX as given and the data behind them.</summary>
    private static byte[] F10Colour(int method, int precedence, int approx, byte[] data) =>
        F10Box("colr", [(byte)method, (byte)precedence, (byte)approx], data);

    /// <summary>A Channel Definition box (ITU-T T.800, I.5.3.6): N, then Cn, Typ, Asoc for each entry.</summary>
    private static byte[] F10Cdef(params (int Channel, int Type, int Association)[] entries) =>
        F10Box("cdef", [F10U16(entries.Length), .. entries.Select(c => (byte[])[.. F10U16(c.Channel), .. F10U16(c.Type), .. F10U16(c.Association)])]);

    /// <summary>A Palette box (ITU-T T.800, I.5.3.4) of 8-bit unsigned columns: NE, NPC, B for each column, the entries one by one.</summary>
    private static byte[] F10Pclr(params byte[][] entries) =>
        F10Box("pclr", [F10U16(entries.Length), [(byte)entries[0].Length], [.. entries[0].Select(_ => (byte)7)], .. entries]);

    /// <summary>A Component Mapping box (ITU-T T.800, I.5.3.5): CMP, MTYP, PCOL for each channel.</summary>
    private static byte[] F10Cmap(params (int Component, int Type, int Column)[] channels) =>
        F10Box("cmap", [.. channels.Select(c => (byte[])[.. F10U16(c.Component), (byte)c.Type, (byte)c.Column])]);

    /// <summary>A Reader Requirements box (ITU-T T.801, M.11.1) of mask length 1 with one standard feature in mask bit 0x80, no vendor features.</summary>
    private static byte[] F10Rreq(int feature) => F10Box("rreq", [1, 0x80, 0x80], F10U16(1), F10U16(feature), [0x80], F10U16(0));

    /// <summary>The boxes in [start, end): type, start and end of the contents.</summary>
    private static List<(string Type, int Start, int End)> F10Boxes(byte[] file, int start, int end)
    {
        var list = new List<(string, int, int)>();
        for (var pos = start; pos + 8 <= end;)
        {
            long length = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(pos));
            var header = 8;
            if (length == 1)
            {
                length = (long)BinaryPrimitives.ReadUInt64BigEndian(file.AsSpan(pos + 8));
                header = 16;
            }
            else if (length == 0) length = end - pos;
            if (length < header || length > end - pos) break;
            list.Add((Encoding.ASCII.GetString(file, pos + 4, 4), pos + header, (int)(pos + length)));
            pos += (int)length;
        }
        return list;
    }

    /// <summary>The Image Header box inside the JP2 Header box of the top level: its NC, BPC and IPR.</summary>
    private static (int Components, int Bpc, int Ipr) F10HeaderOf(byte[] file)
    {
        var jp2h = Assert.Single(F10Boxes(file, 0, file.Length), b => b.Type == "jp2h");
        var ihdr = Assert.Single(F10Boxes(file, jp2h.Start, jp2h.End), b => b.Type == "ihdr");
        return (file[ihdr.Start + 8] << 8 | file[ihdr.Start + 9], file[ihdr.Start + 10], file[ihdr.Start + 13]);
    }

    /// <summary>The compatibility list of the File Type box right behind the signature.</summary>
    private static List<string> F10CompatibilityList(byte[] file)
    {
        var ftyp = F10Boxes(file, 0, file.Length)[1];
        Assert.Equal("ftyp", ftyp.Type);
        return [.. Enumerable.Range(0, (ftyp.End - ftyp.Start - 8) / 4).Select(i => Encoding.ASCII.GetString(file, ftyp.Start + 8 + 4 * i, 4))];
    }

    /// <summary>A codestream marker segment: the marker, Lmar, the parameters.</summary>
    private static byte[] F10Marker(int code, params byte[][] parts)
    {
        var body = parts.SelectMany(p => p).ToArray();
        return [(byte)(code >> 8), (byte)code, .. F10U16(body.Length + 2), .. body];
    }

    private static byte[] F10F32(params float[] values) => [.. values.SelectMany(v =>
    {
        var b = new byte[4];
        BinaryPrimitives.WriteSingleBigEndian(b, v);
        return b;
    })];

    /// <summary>An 8-bit integer and a 16-bit fraction of 65 535 steps (ITU-T T.801, Table A.45).</summary>
    private static byte[] F10Fixed(double v) => [(byte)Math.Floor(v), .. F10U16((int)Math.Round((v - Math.Floor(v)) * 65535))];

    /// <summary>A CBD marker segment (ITU-T T.801, A.3.6): Ncbd, then one BDcbd per component (unsigned, the depths as given).</summary>
    private static byte[] F10Cbd(params int[] depths) => F10Marker(0xFF78, F10U16(depths.Length), [.. depths.Select(d => (byte)(d - 1))]);

    /// <summary>An MCT marker segment in one part (ITU-T T.801, A.3.7: Zmct 0, Ymct 0) with Imct as given, the values as 32-bit floating point.</summary>
    private static byte[] F10Mct(int imct, params float[] values) => F10Marker(0xFF74, F10U16(0), F10U16(imct), F10U16(0), F10F32(values));

    /// <summary>A decorrelation array (array type 1, element type 2: 32-bit floating point) of index 1 to 255, row by row.</summary>
    private static byte[] F10Matrix(int index, params float[] values) => F10Mct(0x0900 | index, values);

    /// <summary>An offset array (array type 2, 32-bit floating point) of index 1 to 255, one value per output.</summary>
    private static byte[] F10Offsets(int index, params float[] values) => F10Mct(0x0A00 | index, values);

    /// <summary>
    /// One component collection of an MCC marker segment (ITU-T T.801, A.3.8): Xmcc 1 (array-based decorrelation), Nmcc and Cmcc, Mmcc and Wmcc,
    /// Tmcc with the irreversible flag, the offset array index and the decorrelation array index.
    /// </summary>
    private static byte[] F10Collection(int[] inputs, int[] outputs, int matrix, int offsets) =>
        [1, .. F10U16(inputs.Length), .. inputs.Select(i => (byte)i), .. F10U16(outputs.Length), .. outputs.Select(o => (byte)o), 0, (byte)offsets, (byte)matrix];

    /// <summary>An MCC marker segment in one part (Zmcc 0, Ymcc 0) of index Imcc with Qmcc the number of collections given.</summary>
    private static byte[] F10Mcc(int index, params byte[][] collections) =>
        F10Marker(0xFF75, [F10U16(0), [(byte)index], F10U16(0), F10U16(collections.Length), .. collections]);

    /// <summary>An MCO marker segment (ITU-T T.801, A.3.9): Nmco and the MCC index of each stage.</summary>
    private static byte[] F10Mco(params int[] stages) => F10Marker(0xFF77, [(byte)stages.Length], [.. stages.Select(s => (byte)s)]);

    /// <summary>An NLT marker segment (ITU-T T.801, A.3.10) of the gamma style (Tnlt 1) with E 1, S 0, T 0, A 1, B 0: a straight line.</summary>
    private static byte[] F10NltLinear(int component, int depth) =>
        F10Marker(0xFF76, F10U16(component), [(byte)(depth - 1), 1], F10Fixed(1), F10Fixed(0), F10Fixed(0), F10Fixed(1), F10Fixed(0));

    /// <summary>An NLT marker segment of the LUT style (Tnlt 2): 8-bit table values over Dmin 0 to Dmax 1.</summary>
    private static byte[] F10NltLut(int component, int depth, params byte[] table) =>
        F10Marker(0xFF76, F10U16(component), [(byte)(depth - 1), 2], F10U16(table.Length - 1), F10U32(0), F10U32(0xFFFFFFFF), [8], table);

    /// <summary>An NLT marker segment that switches the non-linearity off (Tnlt 0) for a component of the depth given.</summary>
    private static byte[] F10NltNone(int component, int depth) => F10Marker(0xFF76, F10U16(component), [(byte)(depth - 1), 0]);

    /// <summary>
    /// A codestream of one-sample tiles with unsigned components of <paramref name="depth"/> bits: the coded coefficient of tile t, component c
    /// is <paramref name="coefficients"/>[c][t] (a sample less 2^(depth − 1) without a component transformation); Rsiz, the multiple component
    /// field of COD, marker segments of the main header and of each tile-part header as given.
    /// </summary>
    private static byte[] F10Codestream(int width, int height, int[][] coefficients, int rsiz = 0, int mct = 0, byte[][]? main = null,
        Func<int, byte[]>? tile = null, int depth = 8)
    {
        var cs = JpxTests.AnnexG.Codestream(new JpxTests.AnnexG.Image
        {
            Width = width, Height = height, Components = [.. coefficients.Select(_ => (depth, false))], Mct = mct, Exponent = depth + 1,
            MainMarkers = [.. main ?? []], TileMarkers = tile, Value = (t, c) => JpxTests.AnnexG.Coded.Full(coefficients[c][t]),
        });
        cs[6] = (byte)(rsiz >> 8);
        cs[7] = (byte)rsiz;
        return cs;
    }

    /// <summary>The samples less 128: the coefficients of 8-bit samples without a component transformation.</summary>
    private static int[] F10Level(params int[] samples) => [.. samples.Select(s => s - 128)];

    private static JpxImage F10Decode(byte[] file) => JpxDecoder.Decode(file, long.MaxValue);

    /// <summary>The problem the document names for an image it could read only in part.</summary>
    private const string F10DamagedProblem = "Mindestens ein Datenstrom ist beschädigt und nur teilweise lesbar.";

    /// <summary>A document of one page that draws <paramref name="jpx"/> (JPXDecode, the size given) as its image /Im1.</summary>
    private static byte[] F10PdfWithJpx(byte[] jpx, int width, int height)
    {
        var pdf = TestPdf.Simple(1);
        var image = pdf.Add(new PdfStream(TestPdf.Dict(("Type", TestPdf.N("XObject")), ("Subtype", TestPdf.N("Image")), ("Width", PdfInteger.Of(width)),
            ("Height", PdfInteger.Of(height)), ("Filter", TestPdf.N("JPXDecode"))), jpx));
        var page = (PdfDictionary)pdf.Get(5);
        page.Set(PdfName.Resources, TestPdf.Dict(("XObject", TestPdf.Dict(("Im1", TestPdf.Ref(image))))));
        pdf.Replace(4, TestPdf.FlateStream("q 100 0 0 100 72 500 cm /Im1 Do Q"u8.ToArray()));
        return pdf.Build();
    }

    private static PdfStream F10Image(PdfDocument doc) =>
        (PdfStream)doc.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!.Get(PdfName.Get("Im1"))!;

    /// <summary>
    /// The problems the document names once the image of its page is decoded for drawing — the image path display, printing, export as an
    /// image, editing, text recognition, codes and redaction share (<see cref="PdfImageDecoder"/>).
    /// </summary>
    private static IReadOnlyList<string> F10ProblemsWhenDrawn(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        Assert.NotNull(PdfImageDecoder.Decode(new ImageSource(F10Image(doc), null, null, false, 0), doc));
        return doc.Problems;
    }

    /// <summary>The save options of a way of writing: „save“, „version 2.0“ (save as another version), „flatten“.</summary>
    private static PdfSaveOptions F10Options(string way, CleanupItems cleanup = CleanupItems.None) => way switch
    {
        "version 2.0" => new PdfSaveOptions { Version = PdfVersion.V20, Cleanup = cleanup, CompressStreams = false },
        "flatten" => new PdfSaveOptions { Flatten = true, Cleanup = cleanup, CompressStreams = false },
        _ => new PdfSaveOptions { Cleanup = cleanup, CompressStreams = false },
    };

    /// <summary>The document written with <paramref name="options"/> and opened again.</summary>
    private static PdfDocument F10Saved(byte[] pdf, PdfSaveOptions options)
    {
        using var doc = PdfDocument.Open(pdf);
        using var output = new MemoryStream();
        PdfWriter.Write(doc, output, options);
        return PdfDocument.Open(output.ToArray());
    }

    // ------------------------------------------------------------ ITU-T T.800, I.5.3: the JP2 Header box

    /// <summary>
    /// ITU-T T.800, I.5.3, sentences 3–7 (writer): a JP2 file has exactly one JP2 Header box, at the top level, behind the File Type box and
    /// before the Contiguous Codestream box. The frame PDF-Knead writes round a bare codestream — grey, RGB, CMYK, grey and RGB with opacity,
    /// a codestream of ITU-T T.801 — has the name „jp2h“ once, as a box of the top level between „ftyp“ and „jp2c“.
    /// </summary>
    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(3, 0, 0)]
    [InlineData(4, 0, 0)]
    [InlineData(2, 1, 0)]
    [InlineData(4, 1, 0)]
    [InlineData(3, 0, 0x8200)]
    public void F10_I53_WrittenFrame_OneHeaderBoxBetweenFileTypeAndCodestream(int components, int opacity, int rsiz)
    {
        var cs = F10Codestream(2, 1, [.. Enumerable.Range(0, components).Select(c => F10Level(10 + c, 200 - c))], rsiz);
        var file = PdfAJpeg2000.Wrap(cs, opacity);
        Assert.NotNull(file);
        var top = F10Boxes(file, 0, file.Length).Select(b => b.Type).ToList();
        Assert.Single(top, t => t == "jp2h");
        Assert.Equal(1, Encoding.ASCII.GetString(file).Split("jp2h").Length - 1);
        int ftyp = top.IndexOf("ftyp"), jp2h = top.IndexOf("jp2h"), jp2c = top.IndexOf("jp2c");
        Assert.True(ftyp >= 0 && ftyp < jp2h && jp2h < jp2c, string.Join(",", top));
    }

    /// <summary>
    /// ITU-T T.800, I.5.3.1, sentences 55–58 (writer, counter-case): IPR 1 says the file has an Intellectual Property box, IPR 0 that it has
    /// none. „Bereinigen: Metadaten“ removes the Intellectual Property box of a JP2 file with IPR 1; the cleaned file has no such box and its
    /// Image Header box says IPR 0.
    /// </summary>
    [Fact]
    public void F10_I531_CleaningTheIntellectualPropertyBox_SetsIprToZero()
    {
        var cs = JpxTests.AnnexG.Lossless8(2, 1, [10, 200]);
        var file = F10Jp2File(F10Box("jp2h", F10IhdrOf(cs, ipr: 1), F10Enumerated(17)), F10Box("jp2i", F10Ascii("<rights>Beispiel</rights>")),
            F10Box("jp2c", cs));
        var cleaned = ObjectMetadata.Jpx(file);
        Assert.NotNull(cleaned);
        Assert.DoesNotContain(F10Boxes(cleaned, 0, cleaned.Length), b => b.Type == "jp2i");
        Assert.Equal(0, F10HeaderOf(cleaned).Ipr);
    }

    /// <summary>
    /// ITU-T T.800, I.5.3.3, sentences 7, 8: under an ICC profile the value x of a channel of n bits stands for the device value
    /// Lmax · x / (2^n − 1) before the profile. A grey channel of 12 bits under a grey profile (METH 2) comes out at 8 bits (Lmax 255) within
    /// one step of 255 · x / 4095 across its range, the profile beside it.
    /// </summary>
    [Fact]
    public void F10_I533_IccChannelOf12Bits_MappedAsLmaxTimesXOver4095()
    {
        int[] x = [0, 15, 16, 2048, 4080, 4095];
        var cs = JpxTests.AnnexG.Lossless(x.Length, 1, [(12, false)], [x]);
        var image = F10Decode(F10Jp2File(F10Box("jp2h", F10IhdrOf(cs), F10Colour(2, 0, 0, CalibratedProfile.SrgbGray())), F10Box("jp2c", cs)));
        Assert.Equal(JpxColor.Icc, image.Color);
        Assert.NotNull(image.IccProfile);
        for (var i = 0; i < x.Length; i++) Assert.True(Math.Abs(image.Samples[i] - 255.0 * x[i] / 4095) < 1, $"x = {x[i]}: {image.Samples[i]}");
    }

    /// <summary>
    /// ITU-T T.800, I.5.3.3, sentences 30–32 and 78 of the table (reader, case): in a JP2 file an ICC profile of METH 2 converts into the PCS
    /// XYZ and belongs to the Monochrome Input or Three-Component Matrix-Based Input class. A JP2 file whose grey profile names the output
    /// class („prtr“) or Lab as its connection space is read and the image shown, and the image counts as damaged (a set behaviour with a
    /// report, as for the other reserved values of the boxes).
    /// </summary>
    [Theory]
    [InlineData(12, "prtr")]
    [InlineData(20, "Lab ")]
    public void F10_I533_ProfileOfAnotherClassOrLabConnectionSpace_ShownAndReported(int field, string value)
    {
        var profile = CalibratedProfile.SrgbGray();
        F10Ascii(value).CopyTo(profile, field);
        var cs = JpxTests.AnnexG.Lossless8(2, 1, [10, 200]);
        var image = F10Decode(F10Jp2File(F10Box("jp2h", F10IhdrOf(cs), F10Colour(2, 0, 0, profile)), F10Box("jp2c", cs)));
        Assert.Equal(2, image.Width);
        Assert.True(image.Truncated);
    }

    /// <summary>
    /// ITU-T T.800, I.5.3.4, sentences 4–6 (reader, case), with I.5.3.5, sentence 7: a JP2 Header box with a Palette box also holds a
    /// Component Mapping box. A file with a palette and no mapping is read and shown, and counts as damaged.
    /// </summary>
    [Fact]
    public void F10_I534_PaletteWithoutMapping_ShownAndReported()
    {
        var cs = JpxTests.AnnexG.Lossless8(2, 1, [0, 1]);
        var image = F10Decode(F10Jp2File(F10Box("jp2h", F10IhdrOf(cs), F10Enumerated(16), F10Pclr([10, 20, 30], [40, 50, 60])), F10Box("jp2c", cs)));
        Assert.Equal(2, image.Width);
        Assert.True(image.Truncated);
    }

    /// <summary>
    /// ITU-T T.800, I.5.3.4, sentences 4–6 (reader, counter-case): without a Palette box there is no Component Mapping box, and there is at
    /// most one Palette box. A file with a mapping and no palette, and one with two palettes, are read and shown, and count as damaged.
    /// </summary>
    [Theory]
    [InlineData("mapping without palette")]
    [InlineData("two palettes")]
    public void F10_I534_MappingWithoutPaletteOrTwoPalettes_ShownAndReported(string kind)
    {
        var cs = JpxTests.AnnexG.Lossless8(2, 1, [0, 1]);
        byte[][] header = kind == "two palettes"
            ? [F10IhdrOf(cs), F10Enumerated(16), F10Pclr([10, 20, 30], [40, 50, 60]), F10Pclr([70, 80, 90], [100, 110, 120]),
                F10Cmap((0, 1, 0), (0, 1, 1), (0, 1, 2))]
            : [F10IhdrOf(cs), F10Enumerated(17), F10Cmap((0, 0, 0))];
        var image = F10Decode(F10Jp2File(F10Box("jp2h", header), F10Box("jp2c", cs)));
        Assert.Equal(2, image.Width);
        Assert.True(image.Truncated);
    }

    /// <summary>
    /// ITU-T T.800, I.5.3.5, sentences 6–10 and 29 of the table (reader, counter-case): there is at most one Component Mapping box, a palette
    /// needs one, and a channel of MTYP 0 has PCOL 0. Files with two mappings, with a palette and no mapping, and with PCOL 7 on a channel of
    /// MTYP 0 are read and shown, and count as damaged.
    /// </summary>
    [Theory]
    [InlineData("two mappings")]
    [InlineData("palette without mapping")]
    [InlineData("column on a direct channel")]
    public void F10_I535_TwoMappingsPaletteWithoutMappingOrColumnOnDirectChannel_ShownAndReported(string kind)
    {
        var palette = F10Pclr([10, 20, 30], [40, 50, 60]);
        byte[] cs;
        byte[][] header;
        switch (kind)
        {
            case "two mappings":
                cs = JpxTests.AnnexG.Lossless8(2, 1, [0, 1]);
                header = [F10IhdrOf(cs), F10Enumerated(16), palette, F10Cmap((0, 1, 0), (0, 1, 1), (0, 1, 2)), F10Cmap((0, 1, 2), (0, 1, 1), (0, 1, 0))];
                break;
            case "palette without mapping":
                cs = JpxTests.AnnexG.Lossless8(2, 1, [0, 1]);
                header = [F10IhdrOf(cs), F10Enumerated(16), palette];
                break;
            default:
                // component 0 the index of the palette, component 1 an opacity mapped directly, but with PCOL 7
                cs = JpxTests.AnnexG.Lossless8(2, 1, [0, 1], [255, 128]);
                header = [F10IhdrOf(cs), F10Enumerated(16), palette, F10Cmap((0, 1, 0), (0, 1, 1), (0, 1, 2), (1, 0, 7)),
                    F10Cdef((0, 0, 1), (1, 0, 2), (2, 0, 3), (3, 1, 0))];
                break;
        }
        var image = F10Decode(F10Jp2File(F10Box("jp2h", header), F10Box("jp2c", cs)));
        Assert.Equal(2, image.Width);
        Assert.True(image.Truncated);
    }

    /// <summary>
    /// ITU-T T.800, I.5.3.6, sentences 2–4 (reader, counter-case): there is at most one Channel Definition box in the JP2 Header box. A file
    /// with two is read and shown, and counts as damaged.
    /// </summary>
    [Fact]
    public void F10_I536_TwoChannelDefinitions_ShownAndReported()
    {
        var cs = JpxTests.AnnexG.Lossless8(2, 1, [10, 200], [255, 128]);
        var image = F10Decode(F10Jp2File(F10Box("jp2h", F10IhdrOf(cs), F10Enumerated(17), F10Cdef((0, 0, 1), (1, 1, 0)), F10Cdef((0, 0, 1), (1, 2, 0))),
            F10Box("jp2c", cs)));
        Assert.Equal(2, image.Width);
        Assert.True(image.Truncated);
    }

    /// <summary>
    /// ITU-T T.800, I.5.3.6, sentences 7, 115 and 116 of the text: a channel may have several descriptions — one opacity channel for the red
    /// and the green channel ({i, 1, 1} and {i, 1, 2}). A file of four components whose last is described so is read with three colours in
    /// their order and one opacity for the image, that of component 3; in PDF the opacity applies to all colour channels (ISO 32000-2, 7.4.9),
    /// so one for red and green only is reported, one described for all three colours is not.
    /// </summary>
    [Fact]
    public void F10_I536_OneChannelTwoDescriptions_OneOpacityForTheImage()
    {
        var cs = JpxTests.AnnexG.Lossless8(2, 1, [10, 11], [20, 21], [30, 31], [200, 100]);
        var image = F10Decode(F10Jp2File(F10Box("jp2h", F10IhdrOf(cs), F10Enumerated(16), F10Cdef((0, 0, 1), (1, 0, 2), (2, 0, 3), (3, 1, 1), (3, 1, 2))),
            F10Box("jp2c", cs)));
        Assert.True(image.Truncated);
        Assert.Equal(3, image.Channels);
        Assert.Equal(new byte[] { 10, 20, 30, 11, 21, 31 }, image.Samples);
        Assert.Equal(new byte[] { 200, 100 }, image.Alpha);
        var all = F10Decode(F10Jp2File(F10Box("jp2h", F10IhdrOf(cs), F10Enumerated(16),
            F10Cdef((0, 0, 1), (1, 0, 2), (2, 0, 3), (3, 1, 1), (3, 1, 2), (3, 1, 3))), F10Box("jp2c", cs)));
        Assert.False(all.Truncated);
        Assert.Equal(new byte[] { 200, 100 }, all.Alpha);
    }

    /// <summary>The file of sentence 30 of the text of I.5.3.6: one unsigned grey component, one signed component as its opacity.</summary>
    private static byte[] F10SignedOpacity()
    {
        var cs = JpxTests.AnnexG.Lossless(2, 1, [(8, false), (8, true)], [[10, 200], [50, -20]]);
        return F10Jp2File(F10Box("jp2h", F10IhdrOf(cs), F10Enumerated(17), F10Cdef((0, 0, 1), (1, 1, 0))), F10Box("jp2c", cs));
    }

    /// <summary>
    /// ITU-T T.800, I.5.3.6, sentence 30 of the text (reader): every opacity channel comes from an unsigned component. A file whose opacity
    /// channel is a signed component is read and shown, and counts as damaged.
    /// </summary>
    [Fact]
    public void F10_I536_OpacityFromSignedComponent_ShownAndReported()
    {
        var image = F10Decode(F10SignedOpacity());
        Assert.Equal(2, image.Width);
        Assert.True(image.Truncated);
    }

    /// <summary>
    /// ITU-T T.800, I.5.3.6, sentence 30 of the text (reach: the image path of display, printing, export as an image, editing, text
    /// recognition, codes and redaction): the same file as the image of a page — drawn, and the document names it as only partly readable.
    /// </summary>
    [Fact]
    public void F10_I536_OpacityFromSignedComponent_OnAPage_ProblemNamed() =>
        Assert.Contains(F10DamagedProblem, F10ProblemsWhenDrawn(F10PdfWithJpx(F10SignedOpacity(), 2, 1)));

    /// <summary>The files of sentences 117–119 of I.5.3.6: two green channels, or two opacity channels for the whole image.</summary>
    private static byte[] F10SamePair(string kind)
    {
        if (kind == "two green channels")
        {
            var four = JpxTests.AnnexG.Lossless8(2, 1, [10, 11], [20, 21], [22, 23], [30, 31]);
            return F10Jp2File(F10Box("jp2h", F10IhdrOf(four), F10Enumerated(16), F10Cdef((0, 0, 1), (1, 0, 2), (2, 0, 2), (3, 0, 3))), F10Box("jp2c", four));
        }
        var five = JpxTests.AnnexG.Lossless8(2, 1, [10, 11], [20, 21], [30, 31], [200, 100], [150, 50]);
        return F10Jp2File(F10Box("jp2h", F10IhdrOf(five), F10Enumerated(16), F10Cdef((0, 0, 1), (1, 0, 2), (2, 0, 3), (3, 1, 0), (4, 1, 0))),
            F10Box("jp2c", five));
    }

    /// <summary>
    /// ITU-T T.800, I.5.3.6, sentences 117–119 of the text (reader): no two channels have the same pair of type and association — one green
    /// channel in RGB, at most one opacity for one colour. Files with two green channels, and with two opacity channels for the whole image,
    /// are read and shown, and count as damaged.
    /// </summary>
    [Theory]
    [InlineData("two green channels")]
    [InlineData("two opacities for the image")]
    public void F10_I536_TwoChannelsWithTheSamePair_ShownAndReported(string kind)
    {
        var image = F10Decode(F10SamePair(kind));
        Assert.Equal(2, image.Width);
        Assert.True(image.Truncated);
    }

    /// <summary>
    /// ITU-T T.800, I.5.3.6, sentences 117–119 of the text (reach: the image path of display, printing, export as an image, editing, text
    /// recognition, codes and redaction): the same files as the image of a page — drawn, and the document names them as only partly readable.
    /// </summary>
    [Theory]
    [InlineData("two green channels")]
    [InlineData("two opacities for the image")]
    public void F10_I536_TwoChannelsWithTheSamePair_OnAPage_ProblemNamed(string kind) =>
        Assert.Contains(F10DamagedProblem, F10ProblemsWhenDrawn(F10PdfWithJpx(F10SamePair(kind), 2, 1)));

    /// <summary>
    /// ITU-T T.800, I.5.4, sentences 2–5 (reader, counter-case): the Contiguous Codestream box follows the JP2 Header box. A file with the
    /// codestream before the header is read and shown with the colour of its header, and counts as damaged.
    /// </summary>
    [Fact]
    public void F10_I54_CodestreamBeforeTheHeaderBox_ShownAndReported()
    {
        var cs = JpxTests.AnnexG.Lossless8(2, 1, [10, 200]);
        var image = F10Decode(F10Jp2File(F10Box("jp2c", cs), F10Box("jp2h", F10IhdrOf(cs), F10Enumerated(17))));
        Assert.Equal(new byte[] { 10, 200 }, image.Samples);
        Assert.True(image.Truncated);
    }
}
