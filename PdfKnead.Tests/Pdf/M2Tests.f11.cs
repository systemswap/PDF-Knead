using System.Buffers.Binary;
using System.Text;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters.Jpx;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Graphics.Icc;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package f11 (ITU-T T.801, M.2 to M.6: the JPX file format, its colour methods, fragments, channel order and the
/// reader requirements): tests written from the sentences of the standard. A bare codestream that needs more than a JP2 reader offers (CMYK, a
/// Part 2 codestream) is saved in a JPX wrapper; the wrapper is walked box by box here, independently of PDF-Knead's code, and its reader
/// requirements are read field by field. A foreign JPX file keeps its bytes; a fragment table before a contiguous codestream box gives the first
/// codestream.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    private static byte[] F11U16(int v) => [(byte)(v >> 8), (byte)v];

    private static byte[] F11U32(long v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];

    /// <summary>A box of ITU-T T.800, I.4: LBox, TBox, the contents.</summary>
    private static byte[] F11Box(string type, params byte[][] parts)
    {
        byte[] content = [.. parts.SelectMany(p => p)];
        return [.. F11U32(8 + content.Length), .. Encoding.ASCII.GetBytes(type), .. content];
    }

    private static readonly byte[] F11Signature = F11Box("jP  ", [0x0D, 0x0A, 0x87, 0x0A]);

    private static byte[] F11FileType(string brand, params string[] compatible) =>
        F11Box("ftyp", [Encoding.ASCII.GetBytes(brand), F11U32(0), .. compatible.Select(Encoding.ASCII.GetBytes)]);

    /// <summary>An Image Header box: height, width, components, the bit depth less one (unsigned; 7: 8 bits), compression type 7.</summary>
    private static byte[] F11Ihdr(int width, int height, int components, int bpc = 7) =>
        F11Box("ihdr", F11U32(height), F11U32(width), F11U16(components), [(byte)bpc, 7, 0, 0]);

    /// <summary>A Colour Specification box of the enumerated method (METH 1) with APPROX 1, which a JPX file needs (ITU-T T.801, M.11.7.2) and a JP2
    /// reader ignores (ITU-T T.800, I.5.3.3).</summary>
    private static byte[] F11Enumerated(int space, params byte[] parameters) => F11Box("colr", [1, 0, 1], F11U32(space), parameters);

    /// <summary>A bare codestream of 64 × 1 pixels of <paramref name="components"/> components, Rsiz as given.</summary>
    private static byte[] F11Codestream(int components, int rsiz)
    {
        var cs = JpxRobustTests.Codestream(0, 64, 64, components, 1, 0, 1, 0);
        (cs[6], cs[7]) = ((byte)(rsiz >> 8), (byte)rsiz);
        return cs;
    }

    /// <summary>
    /// The bare codestreams of the list: the number of components, Rsiz, the colour space the PDF gives and the standard features of
    /// ITU-T T.801, Table M.14 that a reader needs to display them — CMYK (55) and the codestream by its profile: Part 1 unrestricted (5),
    /// profile 1 (4), Part 2 within the restrictions of the JPX baseline (72, which Corrigendum 4 of ITU-T T.801 adds to Table M.14); profile 0
    /// has feature 3, which Corrigendum 4 (M.11.1) deprecates. Part 1 grey and RGB are read
    /// by a JP2 reader (the counter case).
    /// </summary>
    private static (int Components, int Rsiz, string Space, int[] Features) F11Case(string name) => name switch
    {
        "Cmyk" => (4, 0x0000, "DeviceCMYK", [55, 5]),
        "CmykProfile1" => (4, 0x0002, "DeviceCMYK", [55, 4]),
        "CmykProfile0" => (4, 0x0001, "DeviceCMYK", [55]),
        "CmykPart2" => (4, 0x8000, "DeviceCMYK", [55, 72]),
        "GreyPart2" => (1, 0x8000, "DeviceGray", [72]),
        "RgbPart2" => (3, 0x8000, "DeviceRGB", [72]),
        "Rgb" => (3, 0x0000, "DeviceRGB", []),
        "Grey" => (1, 0x0000, "DeviceGray", []),
        _ => throw new ArgumentException(name),
    };

    private static readonly string[] F11JpxNames = ["Cmyk", "CmykProfile1", "CmykProfile0", "CmykPart2", "GreyPart2", "RgbPart2"];

    public static TheoryData<string> F11JpxCases => [.. F11JpxNames];

    /// <summary>The ways that write the whole document through the one writer (<see cref="FbWritingWays"/>).</summary>
    public static TheoryData<string> F11Ways => FbWritingWays;

    /// <summary>A one-page file (300 × 300) drawing each image given as an XObject of its name.</summary>
    private static byte[] F11Page(params (string Name, string? Space, int Width, int Height, byte[] Data)[] images)
    {
        var pdf = new TestPdf();
        var xobjects = new PdfDictionary();
        var content = new StringBuilder();
        for (var i = 0; i < images.Length; i++)
        {
            var (name, space, width, height, data) = images[i];
            var dict = TestPdf.Dict(("Type", TestPdf.N("XObject")), ("Subtype", TestPdf.N("Image")), ("Width", PdfInteger.Of(width)),
                ("Height", PdfInteger.Of(height)), ("Filter", TestPdf.N("JPXDecode")));
            if (space is not null) dict.Set(PdfName.Get("ColorSpace"), TestPdf.N(space));
            xobjects.Set(PdfName.Get(name), TestPdf.Ref(pdf.Add(new PdfStream(dict, data))));
            content.Append($"q 64 0 0 8 10 {10 + 12 * i} cm /{name} Do Q\n");
        }
        var resources = TestPdf.Dict(("XObject", xobjects));
        var contents = pdf.Add(new PdfStream(new PdfDictionary(), Encoding.ASCII.GetBytes(content.ToString())));
        var pages = pdf.Add(new PdfDictionary());
        var page = pdf.Add(TestPdf.Dict(("Type", TestPdf.N("Page")), ("Parent", TestPdf.Ref(pages)), ("MediaBox", TestPdf.Box(0, 0, 300, 300)),
            ("Resources", resources), ("Contents", TestPdf.Ref(contents))));
        pdf.Replace(pages, TestPdf.Dict(("Type", TestPdf.N("Pages")), ("Kids", new PdfArray([TestPdf.Ref(page)])), ("Count", PdfInteger.Of(1))));
        pdf.RootNumber = pdf.Add(TestPdf.Dict(("Type", TestPdf.N("Catalog")), ("Pages", TestPdf.Ref(pages))));
        return pdf.Build();
    }

    /// <summary>The file saved with „Speichern“.</summary>
    private static byte[] F11Saved(byte[] pdf) => FbWrite(pdf, "Speichern").Saved;

    /// <summary>The PDF/A-2b copy of the file.</summary>
    private static byte[] F11PdfA(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        return PdfAExport.Write(doc, PageItem.From(doc), PdfAConformance.A2b).Bytes;
    }

    /// <summary>The stored data, filter, width and height of the image XObject <paramref name="name"/> on the last page.</summary>
    private static (byte[] Data, string? Filter, long? Width, long? Height) F11Stored(byte[] pdf, string name, string? password = null)
    {
        using var doc = PdfDocument.Open(pdf, password);
        var stream = (PdfStream)doc.Pages[^1].Resources!.GetDictionary(PdfName.Get("XObject"))!.Get(PdfName.Get(name))!;
        var d = stream.Dictionary;
        return (doc.GetRawStreamData(stream).ToArray(), d.GetName(PdfName.Filter)?.Value, d.GetInteger(PdfName.Get("Width")),
            d.GetInteger(PdfName.Get("Height")));
    }

    private static readonly Lazy<byte[]> F11BareFile = new(() =>
        F11Page([.. F11JpxNames.Append("Rgb").Append("Grey").Select(n => (n, (string?)F11Case(n).Space, 64, 1, F11Codestream(F11Case(n).Components, F11Case(n).Rsiz)))]));

    private static readonly Lazy<byte[]> F11BareSaved = new(() => F11Saved(F11BareFile.Value));

    /// <summary>The JPX wrapper „Speichern“ wrote for the bare codestream <paramref name="name"/>.</summary>
    private static byte[] F11Wrapper(string name) => F11Stored(F11BareSaved.Value, name).Data;

    /// <summary>
    /// The boxes from <paramref name="s"/> to <paramref name="e"/>: type, start and end of the contents. Asserts that they follow each other
    /// without a gap and that the last one ends at <paramref name="e"/> (ITU-T T.801, M.2.2).
    /// </summary>
    private static List<(string Type, int Start, int End)> F11Boxes(byte[] d, int s, int e)
    {
        var boxes = new List<(string, int, int)>();
        while (s < e)
        {
            Assert.True(e - s >= 8, "Bytes außerhalb einer Box");
            long length = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(s));
            var header = 8;
            if (length == 1)
            {
                length = (long)BinaryPrimitives.ReadUInt64BigEndian(d.AsSpan(s + 8));
                header = 16;
            }
            else if (length == 0) length = e - s;
            Assert.InRange(length, header, e - s);
            boxes.Add((Encoding.ASCII.GetString(d, s + 4, 4), s + header, (int)(s + length)));
            s = (int)(s + length);
        }
        return boxes;
    }

    /// <summary>The fields of a Reader Requirements box (ITU-T T.801, M.11.1) and the number of bytes they take.</summary>
    private sealed record F11Requirements(int MaskLength, ulong FullyUnderstand, ulong Display, (int Code, ulong Mask)[] Standard, int Vendors, int Length);

    private static F11Requirements F11ReadRequirements(byte[] d, int s)
    {
        var at = s;
        var ml = d[at++];
        ulong Mask()
        {
            ulong m = 0;
            for (var i = 0; i < ml; i++) m = m << 8 | d[at++];
            return m;
        }
        var fuam = Mask();
        var dcm = Mask();
        var nsf = d[at] << 8 | d[at + 1];
        at += 2;
        var standard = new (int, ulong)[nsf];
        for (var i = 0; i < nsf; i++)
        {
            var code = d[at] << 8 | d[at + 1];
            at += 2;
            standard[i] = (code, Mask());
        }
        var nvf = d[at] << 8 | d[at + 1];
        at += 2;
        for (var i = 0; i < nvf; i++)
        {
            at += 16;
            Mask();
        }
        return new F11Requirements(ml, fuam, dcm, standard, nvf, at - s);
    }

    /// <summary>The Reader Requirements box of a JPX file, read field by field, with the box itself.</summary>
    private static (F11Requirements Fields, int Start, int End) F11RequirementsOf(byte[] file)
    {
        var (_, s, e) = Assert.Single(F11Boxes(file, 0, file.Length), b => b.Type == "rreq");
        return (F11ReadRequirements(file, s), s, e);
    }

    /// <summary>The brand and the compatibility list of the File Type box.</summary>
    private static (string Brand, long Minor, string[] Compatible) F11FileTypeOf(byte[] file)
    {
        var (_, s, e) = F11Boxes(file, 0, file.Length).First(b => b.Type == "ftyp");
        return (Encoding.ASCII.GetString(file, s, 4), BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(s + 4)),
            [.. Enumerable.Range(0, (e - s - 8) / 4).Select(i => Encoding.ASCII.GetString(file, s + 8 + 4 * i, 4))]);
    }

    private static int F11Bits(ulong mask) => System.Numerics.BitOperations.PopCount(mask);

    // ------------------------------------------------------------ M.2 and M.2.1: JPX for what a JP2 reader cannot read

    /// <summary>
    /// ITU-T T.801, M.2, sentence 4 (writer): a JP2 reader cannot interpret an image in CMYK — so PDF-Knead never wraps one as JP2. A bare CMYK
    /// codestream (Part 1, profile 1, profile 0, Part 2) and a Part 2 codestream of one or three colours, saved with „Speichern“, are stored in a
    /// wrapper that names „jpx “ as brand and not „jp2 “ in its compatibility list; the wrapper is byte for byte the one the PDF/A-2b copy
    /// stores, and the codestream stands unchanged in it.
    /// </summary>
    [Theory]
    [MemberData(nameof(F11JpxCases))]
    public void F11_BareCodestreamBeyondJp2_SavedAsJpxNeverJp2(string name)
    {
        var (components, rsiz, _, _) = F11Case(name);
        var codestream = F11Codestream(components, rsiz);
        var wrapper = F11Wrapper(name);
        Assert.True(wrapper.AsSpan().EndsWith(codestream), "Codestream verändert");
        var (brand, _, compatible) = F11FileTypeOf(wrapper);
        Assert.Equal("jpx ", brand);
        Assert.DoesNotContain("jp2 ", compatible);
        Assert.Equal(wrapper, F11Stored(F11PdfA(F11BareFile.Value), name).Data);
    }

    /// <summary>
    /// ITU-T T.801, M.2, sentence 4 and M.2.1, sentence 5 (writer, the counter case): a Part 1 codestream in grey or RGB, which a JP2 reader
    /// reads, is saved as JP2 — brand „jp2 “ — so that the JPX wrapper is chosen only where it is needed.
    /// </summary>
    [Theory]
    [InlineData("Rgb")]
    [InlineData("Grey")]
    public void F11_BarePart1Codestream_SavedAsJp2(string name)
    {
        var (brand, _, compatible) = F11FileTypeOf(F11Wrapper(name));
        Assert.Equal("jp2 ", brand);
        Assert.Contains("jp2 ", compatible);
        Assert.DoesNotContain(F11Boxes(F11Wrapper(name), 0, F11Wrapper(name).Length), b => b.Type == "rreq");
    }

    /// <summary>
    /// ITU-T T.801, M.2.1, sentence 5 (writer): a file defined completely by ITU-T T.801 has „jpx “ in the BR field of its File Type box. The
    /// JPX wrapper of a saved bare codestream has that brand, minor version 1 (Corrigendum 4 of ITU-T T.801, M.8 sets MinV 1 for files with the
    /// corrections), and holds only boxes that ITU-T T.800 and ITU-T T.801 define, each in its place.
    /// </summary>
    [Theory]
    [MemberData(nameof(F11JpxCases))]
    public void F11_SavedJpxWrapper_BrandJpxAndOnlyBoxesOfTheStandard(string name)
    {
        var wrapper = F11Wrapper(name);
        var (brand, minor, _) = F11FileTypeOf(wrapper);
        Assert.Equal(("jpx ", 1L), (brand, minor));
        var top = F11Boxes(wrapper, 0, wrapper.Length);
        Assert.All(top, b => Assert.Contains(b.Type, (string[])["jP  ", "ftyp", "rreq", "jp2h", "jp2c"]));
        var (_, hs, he) = top.Single(b => b.Type == "jp2h");
        Assert.All(F11Boxes(wrapper, hs, he), b => Assert.Contains(b.Type, (string[])["ihdr", "colr", "cdef", "bpcc"]));
    }

    /// <summary>
    /// ITU-T T.801, M.2.2, sentence 3 (writer, together with M.2, sentence 4): the first box of the saved wrapper starts at its first byte and
    /// the last box ends at its last byte, with no byte between the boxes; the first box is the signature, the second the File Type box.
    /// </summary>
    [Theory]
    [MemberData(nameof(F11JpxCases))]
    public void F11_SavedJpxWrapper_ContiguousBoxesFromFirstToLastByte(string name)
    {
        var wrapper = F11Wrapper(name);
        var top = F11Boxes(wrapper, 0, wrapper.Length);
        Assert.Equal(["jP  ", "ftyp"], top.Take(2).Select(b => b.Type));
        Assert.Equal(wrapper.Length, top[^1].End);
    }

    // ------------------------------------------------------------ M.6: the reader requirements the wrapper states

    /// <summary>
    /// ITU-T T.801, M.6, sentences 6 and 9, and M.6.2, sentence 1 (writer): the expressions of what a reader needs stand in a Reader Requirements
    /// box, which the JPX wrapper of a saved bare codestream has exactly once, right behind the File Type box; the fallback is the File Type
    /// box itself.
    /// </summary>
    [Theory]
    [MemberData(nameof(F11JpxCases))]
    public void F11_SavedJpxWrapper_ReaderRequirementsRightBehindTheFileType(string name)
    {
        var wrapper = F11Wrapper(name);
        var types = F11Boxes(wrapper, 0, wrapper.Length).Select(b => b.Type).ToArray();
        Assert.Equal(["jP  ", "ftyp", "rreq"], types.Take(3));
        Assert.Single(types, t => t == "rreq");
    }

    /// <summary>
    /// ITU-T T.801, M.6, sentences 3, 8 and 12, and M.6.2.2, sentence 3 (writer): the Reader Requirements box describes what the file holds —
    /// as standard features of Table M.14, here CMYK (55) for four colours and the feature of the codestream by its profile; no vendor feature.
    /// Read back, the file asks for nothing PDF-Knead lacks, neither to display nor to understand it fully.
    /// </summary>
    [Theory]
    [MemberData(nameof(F11JpxCases))]
    public void F11_SavedJpxWrapper_NamesExactlyTheFeaturesItNeeds(string name)
    {
        var wrapper = F11Wrapper(name);
        var (fields, s, e) = F11RequirementsOf(wrapper);
        Assert.Equal(F11Case(name).Features.Order(), fields.Standard.Select(f => f.Code).Order());
        Assert.Equal(0, fields.Vendors);
        Assert.Empty(JpxRequirements.Missing(wrapper, s, e));
        Assert.Empty(JpxRequirements.NotUnderstood(wrapper, s, e));
        Assert.Empty(JpxDecoder.Decode(wrapper, long.MaxValue).MissingFeatures);
    }

    /// <summary>
    /// ITU-T T.801, M.6.1.1, sentences 1 and 2 (writer): the Fully Understand Aspects expression covers every item of the file — its mask has a
    /// bit for every column a listed feature stands in, and no bit beyond them, so a reader that has every listed feature understands the file
    /// completely.
    /// </summary>
    [Theory]
    [MemberData(nameof(F11JpxCases))]
    public void F11_SavedJpxWrapper_FullyUnderstandMaskCoversEveryFeature(string name)
    {
        var (fields, _, _) = F11RequirementsOf(F11Wrapper(name));
        var all = fields.Standard.Aggregate(0UL, (m, f) => m | f.Mask);
        Assert.Equal(all, fields.FullyUnderstand);
        Assert.NotEqual(0UL, fields.FullyUnderstand);
    }

    /// <summary>
    /// ITU-T T.801, M.6.1.2, sentence 1 (writer): the Display Contents expression is what a reader needs to display the image — every listed
    /// feature is needed for it, so a reader lacking any one of them leaves a column of the display mask open; with all of them every column is
    /// met.
    /// </summary>
    [Theory]
    [MemberData(nameof(F11JpxCases))]
    public void F11_SavedJpxWrapper_DisplayMaskNeedsEveryListedFeature(string name)
    {
        var (fields, _, _) = F11RequirementsOf(F11Wrapper(name));
        Assert.Equal(fields.Display, fields.Standard.Aggregate(0UL, (m, f) => m | f.Mask) & fields.Display);
        foreach (var (code, _) in fields.Standard)
        {
            var without = fields.Standard.Where(f => f.Code != code).Aggregate(0UL, (m, f) => m | f.Mask);
            Assert.NotEqual(fields.Display, without & fields.Display);
        }
    }

    /// <summary>
    /// ITU-T T.801, M.6.1.3, sentences 8 and 10 (writer): JPX baseline („jpxb“, ITU-T T.801, M.9) is a fallback for readers of a minimal
    /// set of files, among them only the colour spaces of ITU-T T.801, M.9.2.4 — enumerated CMYK is not among them —, and codestreams that need
    /// no extension but the decorrelation and the non-linearity (M.9.2.3). The compatibility list of the saved wrapper never names „jp2 “;
    /// „jpxb“ only for a Part 2 codestream of grey or RGB without other extensions (M.9.2, sentence 3: such a file lists it).
    /// </summary>
    [Theory]
    [MemberData(nameof(F11JpxCases))]
    public void F11_SavedJpxWrapper_NoBaselineFallback(string name) =>
        Assert.Equal(name is "GreyPart2" or "RgbPart2" ? ["jpx ", "jpxb"] : ["jpx "], F11FileTypeOf(F11Wrapper(name)).Compatible);

    /// <summary>
    /// ITU-T T.801, M.6.2, sentences 3, 7 and 8, and M.6.2.1, sentences 52, 53 and 114 (writer): both expressions are encoded in one table — one
    /// list of features with one row of bits each, and two masks over its columns. Each feature's row lies within the columns of the Fully
    /// Understand Aspects mask, the display mask is part of it (displaying is part of understanding), and here, where everything listed is
    /// needed for the display, both masks are the same.
    /// </summary>
    [Theory]
    [MemberData(nameof(F11JpxCases))]
    public void F11_SavedJpxWrapper_OneTableTwoMasksOverItsColumns(string name)
    {
        var (fields, _, _) = F11RequirementsOf(F11Wrapper(name));
        Assert.All(fields.Standard, f => Assert.Equal(f.Mask, f.Mask & fields.FullyUnderstand));
        Assert.Equal(fields.Display, fields.Display & fields.FullyUnderstand);
        Assert.Equal(fields.FullyUnderstand, fields.Display);
    }

    /// <summary>
    /// ITU-T T.801, M.6.2, sentences 5 and 6, and M.6.2.1, sentences 1, 8, 20, 50, 117 and 118 (writer): the expression is factored into
    /// AND-separated sub-expressions of ORs, each a column with a flag per option; every needed feature of the wrapper is a sub-expression of its
    /// own — exactly one bit in its row, a different bit for each — and the masks set the bits of these columns. Read in rows, a feature's row is
    /// its compatibility mask.
    /// </summary>
    [Theory]
    [MemberData(nameof(F11JpxCases))]
    public void F11_SavedJpxWrapper_EachNeededFeatureAColumnOfItsOwn(string name)
    {
        var (fields, _, _) = F11RequirementsOf(F11Wrapper(name));
        Assert.All(fields.Standard, f => Assert.Equal(1, F11Bits(f.Mask)));
        Assert.Equal(fields.Standard.Length, fields.Standard.Select(f => f.Mask).Distinct().Count());
        Assert.Equal(fields.Standard.Length, F11Bits(fields.Display));
    }

    /// <summary>
    /// ITU-T T.801, M.6.2.2, sentences 1, 2 and 4 (writer): the box starts with the mask length in bytes, then the Fully Understand Aspects
    /// and Display Contents masks, the number and list of the standard features with their masks, the number of vendor features (0); nothing
    /// follows. With fewer than nine columns the masks are one byte long.
    /// </summary>
    [Theory]
    [MemberData(nameof(F11JpxCases))]
    public void F11_SavedJpxWrapper_ReaderRequirementsEncodedFieldByField(string name)
    {
        var (fields, s, e) = F11RequirementsOf(F11Wrapper(name));
        Assert.Equal(1, fields.MaskLength);
        Assert.Equal(e - s, fields.Length);
        Assert.Equal(1 + 2 + 2 + 3 * fields.Standard.Length + 2, fields.Length);
    }

    /// <summary>
    /// ITU-T T.801, M.6.2.1, sentences 2–7 (reader): (A &amp; B &amp; C &amp; E) | (D &amp; E) factored as (A | D) &amp; (B | D) &amp; (C | D)
    /// &amp; E, as Tables M.1 to M.3 lay it out — four columns of the display mask, a fifth (F | G) only in the Fully Understand Aspects mask.
    /// With A, B, C, E provided the image is displayed and only F, G are reported as not understood; with D and E but none of A, B, C it is
    /// displayed too; without A and D the first column stays open and both are named.
    /// </summary>
    [Fact]
    public void F11_ReaderRequirements_FactoredExpressionOfTablesM1ToM3()
    {
        // A, B, C, D, E, F, G as feature codes; provided by PDF-Knead: 5, 55, 13, 44, 9 — not provided: 17, 34, 67, 15, 16, 25
        byte[] Box(int a, int b, int c, int d, int e, int f, int g) =>
        [
            1, 0xF8, 0xF0, 0, 7,
            .. F11U16(a), 0x80, .. F11U16(b), 0x40, .. F11U16(c), 0x20, .. F11U16(d), 0xE0, .. F11U16(e), 0x10, .. F11U16(f), 0x08, .. F11U16(g), 0x08,
            0, 0,
        ];
        var first = Box(5, 55, 13, 17, 44, 34, 67);
        Assert.Empty(JpxRequirements.Missing(first, 0, first.Length));
        Assert.Equal([34, 67], JpxRequirements.NotUnderstood(first, 0, first.Length).Order());
        var second = Box(15, 16, 25, 9, 44, 34, 67);
        Assert.Empty(JpxRequirements.Missing(second, 0, second.Length));
        var neither = Box(25, 55, 13, 17, 44, 34, 67);
        Assert.Equal([17, 25], JpxRequirements.Missing(neither, 0, neither.Length).Order());
    }

    /// <summary>
    /// ITU-T T.801, M.2, sentence 4; M.2.1, sentence 5; M.6 to M.6.2.2 (writer, the ways that write the whole document: <see cref="FbWritingWays"/>):
    /// saved as PDF 2.0, the pages twice, merged behind a page of another file, compressed losslessly, flattened, cleaned up, redacted, with a
    /// text layer, with the settings of accessibility, protected and unlocked, each bare codestream of the list is stored in the same wrapper as
    /// with „Speichern“ — the one the tests above walk — and read back it asks for nothing PDF-Knead lacks (docs/FEHLERGEDAECHTNIS.md, No. 1559).
    /// </summary>
    [Theory]
    [MemberData(nameof(F11Ways))]
    public void F11_BareCodestream_EveryWayOfSaving_TheSameJpxWrapper(string way)
    {
        var (saved, password) = FbWrite(F11BareFile.Value, way);
        foreach (var name in F11JpxNames.Append("Rgb").Append("Grey"))
        {
            var (data, filter, _, _) = F11Stored(saved, name, password);
            Assert.Equal("JPXDecode", filter);
            Assert.True(data.AsSpan().SequenceEqual(F11Wrapper(name)), $"{name}: andere Hülle");
            Assert.Empty(JpxDecoder.Decode(data, long.MaxValue).MissingFeatures);
        }
    }

    // ------------------------------------------------------------ foreign JPX files: passed on as they are

    /// <summary>A foreign JPX file of 64 × 1 pixels for <paramref name="kind"/>, each beside or against a sentence of ITU-T T.801.</summary>
    private static byte[] F11Foreign(string kind)
    {
        var rgb = F11Codestream(3, 0);
        var cmyk = F11Codestream(4, 0);
        var jpx = F11FileType("jpx ", "jpx ");
        return kind switch
        {
            // ITU-T T.801, M.2.1, sentence 5: a CMYK file that names „jp2 “ as its brand
            "Jp2BrandForCmyk" => [.. F11Signature, .. F11FileType("jp2 ", "jp2 "), .. F11Box("jp2h", F11Ihdr(64, 1, 4), F11Enumerated(12)),
                .. F11Box("jp2c", cmyk)],
            // ITU-T T.801, M.2.2, sentences 3 and 7: bytes behind the last box
            "BytesBehindTheBoxes" => [.. F11Signature, .. jpx, .. F11Box("jp2h", F11Ihdr(64, 1, 3), F11Enumerated(16)), .. F11Box("jp2c", rgb),
                .. "not a box"u8],
            // ITU-T T.801, M.2.2, sentence 6: boxes of other standards and an unknown one beside those of the file format
            "OtherBoxes" => [.. F11Signature, .. jpx, .. F11Box("xml ", "<a/>"u8.ToArray()), .. F11Box("jp2h", F11Ihdr(64, 1, 3), F11Enumerated(16)),
                .. F11Box("uuid", new byte[16], [1, 2, 3]), .. F11Box("zzzz", [9]), .. F11Box("jp2c", rgb)],
            // ITU-T T.801, M.3.2, sentences 5 and 8–11: CIELab with its seven parameters (RL, OL, RA, OA, RB, OB, IL)
            "LabWithParameters" => [.. F11Signature, .. jpx, .. F11Box("jp2h", F11Ihdr(64, 1, 3),
                F11Enumerated(14, [.. F11U32(100), .. F11U32(0), .. F11U32(170), .. F11U32(85), .. F11U32(200), .. F11U32(100), .. F11U32(0x00443530)])),
                .. F11Box("jp2c", rgb)],
            // ITU-T T.801, M.3.2, sentence 12: CIELab with only the first two of its parameters
            "LabWithSomeParameters" => [.. F11Signature, .. jpx, .. F11Box("jp2h", F11Ihdr(64, 1, 3),
                F11Enumerated(14, [.. F11U32(100), .. F11U32(0)])), .. F11Box("jp2c", rgb)],
            // ITU-T T.801, M.3.6, sentence 3: „jp2 “ in the compatibility list, but the first colour method is Any ICC (3)
            "Jp2CompatibleWithAnyIcc" => [.. F11Signature, .. F11FileType("jpx ", "jpx ", "jp2 "), .. F11Box("jp2h", F11Ihdr(64, 1, 4),
                F11Box("colr", [3, 0, 0], CmykProfile.Bytes()), F11Enumerated(12)), .. F11Box("jp2c", cmyk)],
            // ITU-T T.801, M.4, sentence 36: a fragment in another file (DR 1) without a Data Reference box
            "FragmentElsewhereWithoutReference" => [.. F11Signature, .. jpx, .. F11Box("jp2h", F11Ihdr(64, 1, 3), F11Enumerated(16)),
                .. F11Box("ftbl", F11Box("flst", F11U16(1), F11U32(0), F11U32(0), F11U32(rgb.Length), F11U16(1)))],
            _ => throw new ArgumentException(kind),
        };
    }

    /// <summary>
    /// ITU-T T.801, M.2.1, sentence 5; M.2.2, sentences 1–4, 6 and 7; M.3.2, sentences 5 and 8–12; M.3.6, sentence 3; M.4, sentence 36 (a
    /// foreign part): a JPX file that breaks one of these sentences — a CMYK file with brand „jp2 “, bytes behind the last box, CIELab with only
    /// part of its parameters, „jp2 “ beside a first colour method JP2 does not know, a fragment in another file without a Data Reference box —
    /// or that uses what they allow — boxes of other standards, CIELab with all its parameters — is saved with „Speichern“ byte for byte as it
    /// was, with its /Width and /Height.
    /// </summary>
    [Theory]
    [InlineData("Jp2BrandForCmyk")]
    [InlineData("BytesBehindTheBoxes")]
    [InlineData("OtherBoxes")]
    [InlineData("LabWithParameters")]
    [InlineData("LabWithSomeParameters")]
    [InlineData("Jp2CompatibleWithAnyIcc")]
    [InlineData("FragmentElsewhereWithoutReference")]
    public void F11_ForeignJpxFile_SavedByteForByte(string kind)
    {
        var file = F11Foreign(kind);
        var saved = F11Saved(F11Page(("Im", null, 64, 1, file)));
        var (data, filter, width, height) = F11Stored(saved, "Im");
        Assert.Equal("JPXDecode", filter);
        Assert.True(data.AsSpan().SequenceEqual(file), "Bytes verändert");
        Assert.Equal((64L, 1L), (width, height));
    }

    // ------------------------------------------------------------ M.3.3: Restricted ICC only for restricted profiles

    /// <summary>A JPX file of 2 × 1 pixels in four components, its colour given by a CMYK output profile through colour method <paramref name="method"/>.</summary>
    private static byte[] F11CmykProfileFile(int method) =>
        [.. F11Signature, .. F11FileType("jpx ", "jpx "), .. F11Box("jp2h", F11Ihdr(2, 1, 4), F11Box("colr", [(byte)method, 0, 1], CmykProfile.Bytes())),
            .. F11Box("jp2c", JpxTests.AnnexG.Lossless8(2, 1, [10, 200], [50, 100], [90, 30], [0, 60]))];

    /// <summary>
    /// ITU-T T.801, M.3.3, sentence 5 (reader, against the rule): the Restricted ICC method (2) shall not carry a profile beyond the restricted
    /// classes. A file whose method 2 carries a CMYK output profile is read the way PDF-Knead reads it — through that profile, the same pixels as
    /// with the Any ICC method (3) — and, because the file breaks the rule, the document reports a problem; with method 3 it reports none.
    /// </summary>
    [Fact]
    public void F11_RestrictedIccMethodWithOutputProfile_ReadThroughItAndReported()
    {
        (byte[] Rgba, int Problems) Read(int method)
        {
            using var doc = PdfDocument.Open(F11Page(("Im", null, 2, 1, F11CmykProfileFile(method))));
            var stream = (PdfStream)doc.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!.Get(PdfName.Get("Im"))!;
            var decoded = PdfImageDecoder.Decode(new ImageSource(stream, null, null, false, 0), doc)!;
            return (decoded.Rgba, doc.Problems.Count);
        }
        var any = Read(3);
        var restricted = Read(2);
        Assert.Equal(any.Rgba, restricted.Rgba);
        Assert.Equal(0, any.Problems);
        Assert.True(restricted.Problems > 0, "Verfahren 2 mit einem Ausgabeprofil nicht gemeldet");
    }

    /// <summary>
    /// ITU-T T.801, M.3.3, sentence 5 (the display, which printing, export as an image, editing, text recognition, codes and redaction draw
    /// through): the page with the image of method 2 and a CMYK output profile looks as with method 3, and the document lists a problem.
    /// </summary>
    [Fact]
    public void F11_RestrictedIccMethodWithOutputProfile_PageDrawnAndReported()
    {
        using var any = PdfDocument.Open(F11Page(("Im", null, 2, 1, F11CmykProfileFile(3))));
        using var restricted = PdfDocument.Open(F11Page(("Im", null, 2, 1, F11CmykProfileFile(2))));
        using var a = ContentImageTests.Render(any, any.Pages[0]);
        using var b = ContentImageTests.Render(restricted, restricted.Pages[0]);
        Assert.Equal(a.Bytes, b.Bytes);
        Assert.Empty(any.Problems);
        Assert.NotEmpty(restricted.Problems);
    }

    // ------------------------------------------------------------ M.4 and M.5.1.2: the first codestream, fragments and channel order

    /// <summary>
    /// A JPX file whose first codestream (number 0, 2 × 1 pixels, three components 10/20/30 and 11/21/31) is listed by a Fragment Table box in a
    /// Media Data box behind, and whose second (number 1, 64 × 1) is in a Contiguous Codestream box between them; a Channel Definition box makes
    /// channel 0 green, channel 1 red, channel 2 blue.
    /// </summary>
    private static byte[] F11FragmentFirst()
    {
        var first = JpxTests.AnnexG.Lossless8(2, 1, [10, 11], [20, 21], [30, 31]);
        var second = F11Codestream(3, 0);
        byte[] cdef = [.. F11U16(3), .. F11U16(0), .. F11U16(0), .. F11U16(2), .. F11U16(1), .. F11U16(0), .. F11U16(1), .. F11U16(2), .. F11U16(0), .. F11U16(3)];
        byte[] head = [.. F11Signature, .. F11FileType("jpx ", "jpx "), .. F11Box("jp2h", F11Ihdr(2, 1, 3), F11Enumerated(16), F11Box("cdef", cdef))];
        var codestreamBox = F11Box("jp2c", second);
        var offset = head.Length + 32 + codestreamBox.Length + 8;
        var table = F11Box("ftbl", F11Box("flst", F11U16(1), F11U32(0), F11U32(offset), F11U32(first.Length), F11U16(0)));
        Assert.Equal(32, table.Length);
        return [.. head, .. table, .. codestreamBox, .. F11Box("mdat", first)];
    }

    /// <summary>
    /// ITU-T T.801, M.4, sentences 8–10 (a foreign part), and M.5.1.2, sentences 2, 3, 5 and the sentence Corrigendum 3 of ITU-T T.801 adds
    /// behind 5 (reader): codestreams are numbered in the order of the file from 0, a Fragment Table box counting like a Contiguous Codestream
    /// box; within a codestream the channels follow its components, numbered from 0 for the Channel Definition box. The file of fragments
    /// before a contiguous codestream of another size shows codestream 0 — 2 × 1, the channels as the definition orders them — and saved with
    /// „Speichern“ it keeps its bytes and the /Width and /Height of that codestream.
    /// </summary>
    [Fact]
    public void F11_FragmentTableBeforeCodestreamBox_FirstCodestreamShownAndSized()
    {
        var file = F11FragmentFirst();
        var image = JpxDecoder.Decode(file, long.MaxValue);
        Assert.Equal((2, 1, 3), (image.Width, image.Height, image.Channels));
        Assert.Equal(new byte[] { 20, 10, 30, 21, 11, 31 }, image.Samples);
        var (data, _, width, height) = F11Stored(F11Saved(F11Page(("Im", null, 2, 1, file))), "Im");
        Assert.True(data.AsSpan().SequenceEqual(file), "Bytes verändert");
        Assert.Equal((2L, 1L), (width, height));
    }

    /// <summary>
    /// ITU-T T.801, M.4, sentences 8–10, and M.5.1.2, sentences 2, 3, 5 and 5+ (the ways that write the whole document: <see cref="FbWritingWays"/>):
    /// on each the file of the test above keeps its bytes and the size of codestream 0 (docs/FEHLERGEDAECHTNIS.md, No. 1559).
    /// </summary>
    [Theory]
    [MemberData(nameof(F11Ways))]
    public void F11_FragmentTableBeforeCodestreamBox_EveryWayOfSaving_SizeOfTheFirst(string way)
    {
        var file = F11FragmentFirst();
        var (saved, password) = FbWrite(F11Page(("Im", null, 2, 1, file)), way);
        var (data, filter, width, height) = F11Stored(saved, "Im", password);
        Assert.Equal("JPXDecode", filter);
        Assert.True(data.AsSpan().SequenceEqual(file), "Bytes verändert");
        Assert.Equal((2L, 1L), (width, height));
    }
}
