using System.Text;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Filters.Jpx;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// ITU-T T.800 (06/2019), Annex I, and ITU-T T.801 (08/2002), Annex M: the findings of the readers of part M2f that changed the code, built with
/// the helpers of part f2.
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>The signature box and a file type box of brand „jpx “, compatible with „jpx “, „jp2 “ and „jpxb“ (ITU-T T.801, M.11.1, M.11.2).</summary>
    private static readonly byte[] FbJpxStart =
        [0, 0, 0, 12, (byte)'j', (byte)'P', (byte)' ', (byte)' ', 0x0D, 0x0A, 0x87, 0x0A,
            .. F2Box("ftyp", "jpx "u8.ToArray(), [0, 0, 0, 0], "jpx jp2 jpxb"u8.ToArray())];

    /// <summary>An enumerated colour specification box with its precedence and APPROX 1, „accurate“ (ITU-T T.801, M.11.7.2).</summary>
    private static byte[] FbColr(int enumerated, int precedence = 0) => F2Box("colr", [1, (byte)(sbyte)precedence, 1], F2Be32(enumerated));

    /// <summary>
    /// ITU-T T.801, M.11.7.2: of several colour specifications the reader takes the one of the highest precedence it can use. The image
    /// information names the colour the image is drawn in — sYCC (18) of precedence 1 behind sRGB (16) of precedence 0 — and no longer the
    /// first specification (docs/FEHLERGEDAECHTNIS.md, No. 1545).
    /// </summary>
    [Fact]
    public void Fb_ImageInformation_ColourOfTheHighestPrecedence_AsDrawn()
    {
        var codestream = F2Codestream(new F2Image());
        byte[] file = [.. FbJpxStart, .. F2Box("jp2h", F2Ihdr(8, 4, 3), FbColr(16), FbColr(18, precedence: 1)), .. F2Box("jp2c", codestream)];
        byte[] sycc = [.. FbJpxStart, .. F2Box("jp2h", F2Ihdr(8, 4, 3), FbColr(18)), .. F2Box("jp2c", codestream)];
        Assert.Equal(JpxDecoder.Decode(sycc, long.MaxValue).Samples, JpxDecoder.Decode(file, long.MaxValue).Samples);
        Assert.Equal(18, ImageMetadata.FromJpx(file)!.JpxColor);
    }

    /// <summary>
    /// ITU-T T.801, M.11.7 (sentence 31) and M.9.2.2: the colour group of the first compositing layer header box replaces the colour
    /// specifications of the JP2 header box. The image information names the colour of the layer, sYCC (18), as the image is drawn — before
    /// it read only the JP2 header box and named sRGB (16) (docs/FEHLERGEDAECHTNIS.md, No. 1545).
    /// </summary>
    [Fact]
    public void Fb_ImageInformation_ColourGroupOfTheFirstLayer_AsDrawn()
    {
        var codestream = F2Codestream(new F2Image());
        byte[] file = [.. FbJpxStart, .. F2Box("jp2h", F2Ihdr(8, 4, 3), FbColr(16)), .. F2Box("jplh", F2Box("cgrp", FbColr(18))),
            .. F2Box("jp2c", codestream)];
        byte[] sycc = [.. FbJpxStart, .. F2Box("jp2h", F2Ihdr(8, 4, 3), FbColr(18)), .. F2Box("jp2c", codestream)];
        Assert.Equal(JpxDecoder.Decode(sycc, long.MaxValue).Samples, JpxDecoder.Decode(file, long.MaxValue).Samples);
        Assert.Equal(18, ImageMetadata.FromJpx(file)!.JpxColor);
    }

    /// <summary>
    /// ITU-T T.800, I.5.3.3 with ISO 19005-2, 6.2.4.3: a profile of method 2 the decoder cannot read gives way to the enumerated space behind
    /// it, and the PDF/A output counts the image by that space, as the decoder draws it — YCbCr(2), from uncalibrated RGB (ITU-T T.801
    /// (08/2002), Table M.25), as DeviceRGB, sRGB as device-independent colour (docs/FEHLERGEDAECHTNIS.md, No. 1558). Before it took the
    /// first specification, held the image for device-independent and put no default colour space beside it (docs/FEHLERGEDAECHTNIS.md,
    /// No. 1545).
    /// </summary>
    [Theory]
    [InlineData(3, "DeviceRGB")]
    [InlineData(16, null)]
    public void Fb_PdfA_UnreadableProfileGivesWay_CountedByTheSpaceBehindIt(int enumerated, string? device)
    {
        var codestream = F2Codestream(new F2Image());
        byte[] file = [.. FbJpxStart, .. F2Box("jp2h", F2Ihdr(8, 4, 3), F2Box("colr", [2, 0, 0], new byte[40]), F2Box("colr", [1, 0, 0],
            F2Be32(enumerated))), .. F2Box("jp2c", codestream)];
        Assert.Equal(JpxColor.Rgb, JpxDecoder.Decode(file, long.MaxValue).Color);
        Assert.Equal(enumerated, (int)JpxDecoder.FileColour(file)!.Spec!.EnumCs);
        Assert.Equal(device, PdfAJpeg2000.DeviceSpace(file));
    }

    /// <summary>
    /// ISO 19005-2, 6.2.4.3 with ITU-T T.801 (08/2002), Table M.25: a JPEG 2000 image without /ColorSpace in an enumerated space whose
    /// colorimetry the table fixes by a standard is device-independent colour and needs no output intent; bi-level, YCbCr(2), CMY, CMYK, YCCK
    /// and a value the table does not define count as the device space of their channels. Before every enumerated space counted as device
    /// colour, and an sRGB or greyscale image in a file without an output intent was reported, which the reference validator accepts
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1558).
    /// </summary>
    [Theory]
    [InlineData(0, 1, "DeviceGray")]
    [InlineData(1, 3, null)]
    [InlineData(3, 3, "DeviceRGB")]
    [InlineData(4, 3, null)]
    [InlineData(9, 3, null)]
    [InlineData(11, 3, "DeviceRGB")]
    [InlineData(12, 4, "DeviceCMYK")]
    [InlineData(13, 4, "DeviceCMYK")]
    [InlineData(14, 3, null)]
    [InlineData(15, 1, "DeviceGray")]
    [InlineData(16, 3, null)]
    [InlineData(17, 1, null)]
    [InlineData(18, 3, null)]
    [InlineData(19, 3, null)]
    [InlineData(20, 3, null)]
    [InlineData(21, 3, null)]
    [InlineData(22, 3, null)]
    [InlineData(23, 3, null)]
    [InlineData(24, 3, null)]
    [InlineData(25, 3, "DeviceRGB")]
    public void Fb_PdfA_EnumeratedSpace_DeviceColourOnlyWithoutColorimetry(int enumerated, int components, string? device)
    {
        var codestream = F2Codestream(new F2Image { Components = components });
        byte[] file = [.. FbJpxStart, .. F2Box("jp2h", F2Ihdr(8, 4, components), FbColr(enumerated)), .. F2Box("jp2c", codestream)];
        Assert.Equal(device, PdfAJpeg2000.DeviceSpace(file));
        var pdf = F2PdfWithImage(file, ("Width", PdfInteger.Of(8)), ("Height", PdfInteger.Of(4)));
        using var doc = PdfDocument.Open(pdf);
        var reported = PdfACheck.Check(doc, PdfAConformance.A2b).Select(v => v.Id).ToHashSet();
        foreach (var (rule, name) in new[] { (PdfARules.DeviceGray, "DeviceGray"), (PdfARules.DeviceRgb, "DeviceRGB"), (PdfARules.DeviceCmyk, "DeviceCMYK") })
        {
            var id = rule.Id(PdfAConformance.A2b);
            Assert.NotNull(id);
            Assert.Equal(name == device, reported.Contains(id));
        }
    }

    /// <summary>
    /// ISO 32000-2, 8.9.5 and 7.4.9 with ISO 19005-2, 6.2.4.3: a JPEG 2000 image of two components with /SMaskInData 1 draws one grey channel
    /// and takes its opacity from the second. The PDF/A check counts the image as DeviceGray — before it counted the two channels as one
    /// colour, found no device space for two and let the image pass without an output intent (docs/FEHLERGEDAECHTNIS.md, No. 1545).
    /// </summary>
    [Fact]
    public void Fb_PdfA_TwoComponentsWithSMaskInData_CountedAsDeviceGray()
    {
        var codestream = F2Codestream(new F2Image { Components = 2 });
        var pdf = F2PdfWithImage(codestream, ("Width", PdfInteger.Of(8)), ("Height", PdfInteger.Of(4)), ("SMaskInData", PdfInteger.Of(1)));
        using var doc = PdfDocument.Open(pdf);
        Assert.Contains(PdfACheck.Check(doc, PdfAConformance.A2b), v => v.Id == PdfARules.DeviceGray.Id(PdfAConformance.A2b));
        Assert.Null(PdfAJpeg2000.DeviceSpace(codestream));
        Assert.Equal("DeviceGray", PdfAJpeg2000.DeviceSpace(codestream, 1));
    }

    /// <summary>
    /// The image information reads the start of the image data only (<see cref="Core.Pdf.Graphics.ImageInspector"/>); the colour needs the
    /// main header of the codestream, not its tiles. A file cut in the middle of its tile still names its colour.
    /// </summary>
    [Fact]
    public void Fb_ImageInformation_FileCutInItsTile_StillNamesTheColour()
    {
        var codestream = F2Codestream(new F2Image());
        byte[] file = [.. F2Start, .. F2Box("jp2h", F2Ihdr(8, 4, 3), F2Colr(16)), .. F2Box("jp2c", codestream)];
        var sot = Enumerable.Range(2, codestream.Length - 3).First(i => codestream[i] == 0xFF && codestream[i + 1] == 0x90);
        var cut = file.Length - codestream.Length + sot + 16;
        Assert.True(cut < file.Length - 4);
        Assert.Equal(16, ImageMetadata.FromJpx(file.AsSpan(0, cut))!.JpxColor);
    }

    /// <summary>
    /// ISO 19005-2, 6.2.8.3: of several colour specifications a conforming reader uses only the one marked with APPROX 1. The PDF/A check
    /// counts that one — here an ICC profile, so no device colour —, even where the precedence of ITU-T T.801, M.11.7.2 has the decoder draw by
    /// the enumerated sRGB marked APPROX 2 (docs/FEHLERGEDAECHTNIS.md, No. 1545).
    /// </summary>
    [Fact]
    public void Fb_PdfA_OfSeveralSpecificationsTheOneMarkedApprox1_Counts()
    {
        var codestream = F2Codestream(new F2Image());
        var icc = F2Box("colr", [2, 0, 1], Core.Pdf.Graphics.Icc.CalibratedProfile.Srgb());
        var srgb = F2Box("colr", [1, 1, 2], F2Be32(16));
        byte[] file = [.. FbJpxStart, .. F2Box("jp2h", F2Ihdr(8, 4, 3), icc, srgb), .. F2Box("jp2c", codestream)];
        Assert.Equal(JpxColor.Rgb, JpxDecoder.Decode(file, long.MaxValue).Color);
        Assert.Null(PdfAJpeg2000.DeviceSpace(file));
        Assert.Empty(PdfAJpeg2000.Faults(file, imageColourSpace: false));
    }

    /// <summary>
    /// ITU-T T.800, I.3.2 and I.5.3.3: the restricted ICC method takes a monochrome or three-component matrix-based profile. An RGB input
    /// profile without one of its colorant columns or tone curves is none: the image is read as before and reported as damaged (S-A A321) —
    /// before only class, colour space and PCS were looked at (docs/FEHLERGEDAECHTNIS.md, No. 1545). The complete profile is not reported.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("rXYZ")]
    [InlineData("bTRC")]
    public void Fb_RestrictedProfile_WithoutItsMatrixOrCurves_Reported(string? missing)
    {
        var profile = Core.Pdf.Graphics.Icc.CalibratedProfile.Srgb();
        "scnr"u8.CopyTo(profile.AsSpan(12));
        var count = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(profile.AsSpan(128));
        var renamed = false;
        for (var i = 0; i < count && missing is not null; i++)
            if (System.Text.Encoding.ASCII.GetString(profile, 132 + 12 * i, 4) == missing)
            {
                "zzzz"u8.CopyTo(profile.AsSpan(132 + 12 * i));
                renamed = true;
            }
        Assert.Equal(missing is not null, renamed);
        var codestream = F2Codestream(new F2Image());
        byte[] file = [.. F2Start, .. F2Box("jp2h", F2Ihdr(8, 4, 3), F2Box("colr", [2, 0, 0], profile)), .. F2Box("jp2c", codestream)];
        var read = F2Decode(file);
        Assert.NotNull(read);
        Assert.Equal(missing is not null, read.Value.Truncated);
    }

    /// <summary>
    /// ITU-T T.800, A.5.2: with CAP and the extended capabilities of ISO/IEC 15444-15 the decoder refuses the code-blocks, but the colour of the
    /// image is that of its main header and boxes all the same — the PDF/A check counts the three components as DeviceRGB, the image
    /// information names the colour of the file, as other readers draw it (docs/FEHLERGEDAECHTNIS.md, No. 1545).
    /// </summary>
    [Fact]
    public void Fb_ExtendedCapabilities_DecoderRefuses_TheColourIsKnownAllTheSame()
    {
        var cap = F2Seg(0xFF50, 0x00, 0x02, 0x00, 0x00, 0x00, 0x00);
        var codestream = F2Codestream(new F2Image { Rsiz = 0x4000, Scod = 0x20, AfterSiz = [cap] });
        Assert.Throws<JpxException>(() => JpxDecoder.Decode(codestream, long.MaxValue));
        Assert.Equal("DeviceRGB", PdfAJpeg2000.DeviceSpace(codestream));
        Assert.Equal(16, ImageMetadata.FromJpx(F2Jp2(codestream))!.JpxColor);
    }

    /// <summary>Boxes nested in <paramref name="depth"/> Grouping boxes (ITU-T T.801 06/2021, M.11.25).</summary>
    private static byte[] FbGrouped(int depth, params byte[][] boxes) =>
        depth == 0 ? [.. boxes.SelectMany(b => b)] : F2Box("grp ", FbGrouped(depth - 1, boxes));

    /// <summary>
    /// ISO 19005-2, 6.2.8.3 with ITU-T T.801, M.11.25: the boxes of a Grouping box count as if they stood at its level, and the decoder reads a
    /// JP2 Header box in Grouping boxes up to eight deep (reported, S-A A321). The PDF/A check reads the boxes as the decoder does and finds the
    /// two colour channels of its image header, five Grouping boxes deep — before it walked only into JP2 Header boxes, four deep, found no
    /// image header and let the image pass (docs/FEHLERGEDAECHTNIS.md, No. 1546).
    /// </summary>
    [Fact]
    public void Fb_PdfA_HeaderInGroupingBoxes_Checked()
    {
        var codestream = F2Codestream(new F2Image { Components = 2 });
        byte[] file = [.. FbJpxStart, .. FbGrouped(5, F2Box("jp2h", F2Ihdr(8, 4, 2), F2Colr(17))), .. F2Box("jp2c", codestream)];
        Assert.NotNull(F2Decode(file));
        Assert.Contains(PdfAJpeg2000.Faults(file, imageColourSpace: false), f => f.Rule == PdfARules.JpxChannels);
    }

    /// <summary>
    /// ITU-T T.800, I.5.3.7 with ITU-T T.801, M.11.25: the image information reads the resolution of a JP2 Header box in Grouping boxes, as the
    /// decoder reads that header — before it went three deep and not into Grouping boxes (docs/FEHLERGEDAECHTNIS.md, No. 1546).
    /// </summary>
    [Fact]
    public void Fb_ImageInformation_ResolutionInAGroupedHeader_Found()
    {
        var codestream = F2Codestream(new F2Image());
        // capture resolution of 3780 pixels per metre (96 dpi) both ways: numerator and denominator vertical, then horizontal, then the exponents
        var resc = F2Box("resc", F2Be16(3780), F2Be16(1), F2Be16(3780), F2Be16(1), [0, 0]);
        byte[] file = [.. FbJpxStart, .. FbGrouped(2, F2Box("jp2h", F2Ihdr(8, 4, 3), F2Colr(16), F2Box("res ", resc))), .. F2Box("jp2c", codestream)];
        var dpi = ImageMetadata.FromJpx(file)!.StoredDpi;
        Assert.NotNull(dpi);
        Assert.Equal(96, dpi.Value.X, 1);
        Assert.Equal(96, dpi.Value.Y, 1);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.9 and 8.9.5.1: /Width and /Height are set from the codestream the decoder draws — here the first codestream, in a Grouping
    /// box (ITU-T T.801, M.11.25) — before only the top level was walked, and the codestream was not found (docs/FEHLERGEDAECHTNIS.md,
    /// No. 1546).
    /// </summary>
    [Fact]
    public void Fb_SizeOfTheImage_CodestreamInAGroupingBox_Found()
    {
        var codestream = F2Codestream(new F2Image());
        byte[] file = [.. FbJpxStart, .. F2Box("jp2h", F2Ihdr(8, 4, 3), F2Colr(16)), .. FbGrouped(1, F2Box("jp2c", codestream))];
        Assert.NotNull(F2Decode(file));
        Assert.Equal((8L, 4L), ImageDataConformance.CodestreamSize(file));
    }

    /// <summary>
    /// ITU-T T.801, M.11.3 and ITU-T T.800, I.4 (on the path „Bereinigen“): the decoder reads a Fragment Table box whose length reaches beyond the
    /// end of the file cut to that end (S-A A134) and puts its fragments together. Cleaning removes the XML box in front and moves the offsets
    /// of the fragments back with it: the image stays the same — before the search for fragment lists stopped at that box, the offsets kept
    /// pointing where the codestream had been, and the image was lost (docs/FEHLERGEDAECHTNIS.md, No. 1546).
    /// </summary>
    [Fact]
    public void Fb_Cleaning_FragmentTableCutAtTheEnd_ImageKept()
    {
        var codestream = F2Codestream(new F2Image());
        byte[] before = [.. FbJpxStart, .. F2Box("jp2h", F2Ihdr(8, 4, 3), F2Colr(16)), .. F9Xml];
        var media = F2Box("mdat", codestream);
        // one fragment: OFF (8 bytes), LEN, DR 0 (in this file)
        var list = F2Box("flst", F2Be16(1), [0, 0, 0, 0], F2Be32(before.Length + 8), F2Be32(codestream.Length), F2Be16(0));
        var table = F2Box("ftbl", list);
        table[3] += 100;
        byte[] file = [.. before, .. media, .. table];
        var shown = F2Decode(file);
        Assert.NotNull(shown);
        var cleaned = ObjectMetadata.Jpx(file);
        Assert.NotNull(cleaned);
        Assert.DoesNotContain("Mustermann", Encoding.ASCII.GetString(cleaned));
        Assert.Equal(shown.Value.Planes, F2Decode(cleaned)?.Planes);
    }

    /// <summary>A Palette box (ITU-T T.800, I.5.3.4) of three 8-bit columns with <paramref name="entries"/> given and <paramref name="stored"/> entries stored.</summary>
    private static byte[] FbPclr(int entries, int stored, int shift = 0) =>
        F2Box("pclr", F2Be16(entries), [3, 7, 7, 7], [.. Enumerable.Range(0, stored).SelectMany(i => (byte[])[(byte)(i + shift), (byte)(255 - i), (byte)(i * 7)])]);

    /// <summary>A Component Mapping box (ITU-T T.800, I.5.3.5): component 0 mapped through the palette columns given.</summary>
    private static byte[] FbCmap(params int[] columns) => F2Box("cmap", [.. columns.SelectMany(c => (byte[])[0, 0, 1, (byte)c])]);

    /// <summary>
    /// The files of <see cref="Fb_Wrapper_RuleBroken_ReadAndReported"/> and <see cref="Fb_Wrapper_RuleKept_NotReported"/>: a JP2 or JPX file of the
    /// test codestream with one rule of the wrapper broken or kept.
    /// </summary>
    private static byte[] FbWrapper(string kind)
    {
        var three = F2Codestream(new F2Image());
        var one = F2Codestream(new F2Image { Components = 1 });
        var four = F2Codestream(new F2Image { Components = 4 });
        var jp2c = F2Box("jp2c", three);
        var header = F2Box("jp2h", F2Ihdr(8, 4, 3), F2Colr(16));
        byte[] signature = [0, 0, 0, 12, (byte)'j', (byte)'P', (byte)' ', (byte)' ', 0x0D, 0x0A, 0x87, 0x0A];
        byte[] ep = [.. F2Be32(100), .. F2Be32(0), .. F2Be32(170), .. F2Be32(128), .. F2Be32(200), .. F2Be32(96)];
        // the test codestream with signed components (Ssiz bit 7, ITU-T T.800, Table A.11) and an image header that says so (Table I.5)
        static byte[] Signed(byte[] codestream, int components)
        {
            var signed = (byte[])codestream.Clone();
            for (var k = 0; k < components; k++) signed[42 + 3 * k] |= 0x80;
            return signed;
        }
        static byte[] SignedIhdr(int components) => F2Box("ihdr", F2Be32(4), F2Be32(8), F2Be16(components), [0x87, 7, 0, 0]);
        byte[] Fragmented(string box)
        {
            byte[] before = [.. FbJpxStart, .. F2Box("jp2h", F2Ihdr(8, 4, 3), FbColr(16))];
            var list = F2Box("flst", F2Be16(1), [0, 0, 0, 0], F2Be32(before.Length + 8), F2Be32(three.Length), F2Be16(0));
            return [.. before, .. F2Box(box, three), .. F2Box("ftbl", list)];
        }
        return kind switch
        {
            // ITU-T T.800, I.5.1 and I.5.2: one signature box and one file type box, at the start
            "second signature box" => [.. F2Start, .. header, .. jp2c, .. signature],
            "second file type box" => [.. F2Start, .. F2Box("ftyp", "jp2 "u8.ToArray(), [0, 0, 0, 0], "jp2 "u8.ToArray()), .. header, .. jp2c],
            // ITU-T T.800, I.2.2, Table I.2: one JP2 Header box
            "two JP2 Header boxes" => [.. F2Start, .. header, .. header, .. jp2c],
            "no JP2 Header box" => [.. F2Start, .. jp2c],
            // ITU-T T.800, I.5.3 and I.5.3.1: the Image Header box first, 14 bytes, compression type 7
            "image header behind the colour" => [.. F2Start, .. F2Box("jp2h", F2Colr(16), F2Ihdr(8, 4, 3)), .. jp2c],
            "image header of 12 bytes" => [.. F2Start, .. F2Box("jp2h", F2Box("ihdr", F2Be32(4), F2Be32(8), F2Be16(3), [7, 7]), F2Colr(16)), .. jp2c],
            "compression type 0" => [.. F2Start, .. F2Box("jp2h", F2Box("ihdr", F2Be32(4), F2Be32(8), F2Be16(3), [7, 0, 0, 0]), F2Colr(16)), .. jp2c],
            // ITU-T T.800, I.5.3: at least one Colour Specification box
            "no colour specification" => [.. F2Start, .. F2Box("jp2h", F2Ihdr(8, 4, 3)), .. jp2c],
            // ITU-T T.800, I.5.3.4 and I.5.3.5: NE from 1 to 1 024, all entries stored, a column the palette has
            "palette of 1 025 entries" => [.. F2Start, .. F2Box("jp2h", F2Ihdr(8, 4, 1), F2Colr(16), FbPclr(1025, 1025), FbCmap(0, 1, 2)), .. F2Box("jp2c", one)],
            "palette shorter than its entries" => [.. F2Start, .. F2Box("jp2h", F2Ihdr(8, 4, 1), F2Colr(16), FbPclr(256, 10), FbCmap(0, 1, 2)), .. F2Box("jp2c", one)],
            "channel mapped to a missing column" => [.. F2Start, .. F2Box("jp2h", F2Ihdr(8, 4, 1), F2Colr(16), FbPclr(256, 256), FbCmap(0, 1, 3)), .. F2Box("jp2c", one)],
            "palette of 256 entries" => [.. F2Start, .. F2Box("jp2h", F2Ihdr(8, 4, 1), F2Colr(16), FbPclr(256, 256), FbCmap(0, 1, 2)), .. F2Box("jp2c", one)],
            // ITU-T T.800, I.5.3.3: the first colour specification of a JP2 file names sRGB, greyscale or sYCC; PREC and APPROX are ignored there
            "CIEJab first in a JP2 file" => [.. F2Start, .. F2Box("jp2h", F2Ihdr(8, 4, 3), F2Colr(19), F2Colr(16)), .. jp2c],
            "precedence and approximation in a JP2 file" => [.. F2Start, .. F2Box("jp2h", F2Ihdr(8, 4, 3), F2Box("colr", [1, 2, 3], F2Be32(16))), .. jp2c],
            // ITU-T T.801, M.11.7.2: APPROX 0 is not allowed in a JPX file
            "approximation 0 in a JPX file" => [.. FbJpxStart, .. F2Box("jp2h", F2Ihdr(8, 4, 3), F2Box("colr", [1, 0, 0], F2Be32(16))), .. jp2c],
            "approximation 1 in a JPX file" => [.. FbJpxStart, .. F2Box("jp2h", F2Ihdr(8, 4, 3), FbColr(16)), .. jp2c],
            // ITU-T T.801, M.11.7 and M.11.7.6: one Opacity box, and none beside a Channel Definition box of the same header
            "two Opacity boxes" => [.. FbJpxStart, .. F2Box("jp2h", F2Ihdr(8, 4, 4), FbColr(16)), .. F2Box("jplh", F2Box("opct", [0]), F2Box("opct", [0])),
                .. F2Box("jp2c", four)],
            "Opacity box beside a channel definition" => [.. FbJpxStart, .. F2Box("jp2h", F2Ihdr(8, 4, 4), FbColr(16)),
                .. F2Box("jplh", F2Cdef((0, 0, 1), (1, 0, 2), (2, 0, 3), (3, 1, 0)), F2Box("opct", [0])), .. F2Box("jp2c", four)],
            "channel definition in the JP2 Header box, Opacity box in the layer" => [.. FbJpxStart,
                .. F2Box("jp2h", F2Ihdr(8, 4, 4), FbColr(16), F2Cdef((0, 0, 1), (1, 0, 2), (2, 0, 3), (3, 1, 0))), .. F2Box("jplh", F2Box("opct", [0])),
                .. F2Box("jp2c", four)],
            // ITU-T T.801, M.11.7.4.1, Table M.29: the parameters of CIELab are all seven fields or none
            "CIELab with six parameters" => [.. FbJpxStart, .. F2Box("jp2h", F2Ihdr(8, 4, 3), F2Box("colr", [1, 0, 1], F2Be32(14), ep)), .. jp2c],
            "CIELab with seven parameters" => [.. FbJpxStart, .. F2Box("jp2h", F2Ihdr(8, 4, 3), F2Box("colr", [1, 0, 1], F2Be32(14), ep, F2Be32(0x00443530))), .. jp2c],
            // PIMA 7667, 4.1: e-sRGB in 10, 12 or 16 bits per channel
            "e-sRGB of 8 bits" => [.. FbJpxStart, .. F2Box("jp2h", F2Ihdr(8, 4, 3), FbColr(20)), .. jp2c],
            "e-sRGB of 16 bits" => [.. FbJpxStart, .. F2Box("jp2h", F2Ihdr(8, 4, 3, 16), FbColr(20)), .. F2Box("jp2c", F2Codestream(new F2Image { Depth = 16 }))],
            // ITU-T T.801, M.4: the fragments of a codestream lie in Media Data boxes
            "fragment outside the Media Data boxes" => Fragmented("free"),
            "fragment in a Media Data box" => Fragmented("mdat"),
            // ITU-T T.800, I.4: a box of length 0 inside a superbox makes the length of that superbox 0 too
            "length 0 inside the JP2 Header box" => [.. F2Start, .. F2Box("jp2h", F2Ihdr(8, 4, 3), [0, 0, 0, 0, .. "colr"u8.ToArray(), 1, 0, 0, .. F2Be32(16)]), .. jp2c],
            // ITU-T T.800, I.5.3: the colour specifications of the JP2 Header box stand one behind the other
            "colour specifications with a box between them" =>
                [.. F2Start, .. F2Box("jp2h", F2Ihdr(8, 4, 3), F2Colr(16), F2Box("free", [0]), F2Colr(17)), .. jp2c],
            "colour specifications one behind the other" =>
                [.. F2Start, .. F2Box("jp2h", F2Ihdr(8, 4, 3), F2Colr(16), F2Colr(17), F2Box("free", [0])), .. jp2c],
            // ITU-T T.800, I.5.3.3, Table I.10: sRGB, greyscale and sYCC of a JP2 file have unsigned components
            "sRGB of signed components in a JP2 file" => [.. F2Start, .. F2Box("jp2h", SignedIhdr(3), F2Colr(16)), .. F2Box("jp2c", Signed(three, 3))],
            "greyscale of signed components in a JP2 file" =>
                [.. F2Start, .. F2Box("jp2h", SignedIhdr(1), F2Colr(17)), .. F2Box("jp2c", Signed(one, 1))],
            "sYCC of signed components in a JP2 file" => [.. F2Start, .. F2Box("jp2h", SignedIhdr(3), F2Colr(18)), .. F2Box("jp2c", Signed(three, 3))],
            "sRGB of signed components in a JPX file" => [.. FbJpxStart, .. F2Box("jp2h", SignedIhdr(3), FbColr(16)), .. F2Box("jp2c", Signed(three, 3))],
            "sRGB of unsigned components in a JP2 file" => [.. F2Start, .. F2Box("jp2h", F2Ihdr(8, 4, 3), F2Colr(16)), .. jp2c],
            _ => throw new ArgumentException(kind),
        };
    }

    /// <summary>
    /// ITU-T T.800, I.4 to I.5.3.5, ITU-T T.801, M.4 to M.11.7.6 and PIMA 7667, 4.1: a rule of the wrapper the decoder can read past is broken —
    /// the image is read as before and reported as damaged (S-A A321); before it counted as whole. The three reference readers read most of these
    /// files, some refuse them (tools/normabgleich/proben/lesetoleranzen_m2f_huelle.py); in the test collection only the first colour
    /// specification of ITU-T T.801 in a JP2 file occurs (docs/FEHLERGEDAECHTNIS.md, No. 1547). Colour specifications with other boxes
    /// between them and sRGB, greyscale or sYCC of signed components in a JP2 file all three readers draw as their counterparts; none occurs in
    /// the test collection (docs/FEHLERGEDAECHTNIS.md, No. 1557).
    /// </summary>
    [Theory]
    [InlineData("second signature box")]
    [InlineData("second file type box")]
    [InlineData("two JP2 Header boxes")]
    [InlineData("no JP2 Header box")]
    [InlineData("image header behind the colour")]
    [InlineData("image header of 12 bytes")]
    [InlineData("compression type 0")]
    [InlineData("no colour specification")]
    [InlineData("palette of 1 025 entries")]
    [InlineData("palette shorter than its entries")]
    [InlineData("channel mapped to a missing column")]
    [InlineData("CIEJab first in a JP2 file")]
    [InlineData("approximation 0 in a JPX file")]
    [InlineData("two Opacity boxes")]
    [InlineData("Opacity box beside a channel definition")]
    [InlineData("CIELab with six parameters")]
    [InlineData("e-sRGB of 8 bits")]
    [InlineData("fragment outside the Media Data boxes")]
    [InlineData("length 0 inside the JP2 Header box")]
    [InlineData("colour specifications with a box between them")]
    [InlineData("sRGB of signed components in a JP2 file")]
    [InlineData("greyscale of signed components in a JP2 file")]
    [InlineData("sYCC of signed components in a JP2 file")]
    public void Fb_Wrapper_RuleBroken_ReadAndReported(string kind)
    {
        var image = JpxDecoder.Decode(FbWrapper(kind), long.MaxValue);
        Assert.Equal((8, 4), (image.Width, image.Height));
        Assert.True(image.Truncated);
    }

    /// <summary>The counterparts of <see cref="Fb_Wrapper_RuleBroken_ReadAndReported"/> that keep the rule: read and not reported.</summary>
    [Theory]
    [InlineData("palette of 256 entries")]
    [InlineData("precedence and approximation in a JP2 file")]
    [InlineData("approximation 1 in a JPX file")]
    [InlineData("channel definition in the JP2 Header box, Opacity box in the layer")]
    [InlineData("CIELab with seven parameters")]
    [InlineData("e-sRGB of 16 bits")]
    [InlineData("fragment in a Media Data box")]
    [InlineData("colour specifications one behind the other")]
    [InlineData("sRGB of signed components in a JPX file")]
    [InlineData("sRGB of unsigned components in a JP2 file")]
    public void Fb_Wrapper_RuleKept_NotReported(string kind)
    {
        var image = JpxDecoder.Decode(FbWrapper(kind), long.MaxValue);
        Assert.Equal((8, 4), (image.Width, image.Height));
        Assert.False(image.Truncated);
    }

    /// <summary>
    /// ITU-T T.801, M.11.7.4.1: CIELab with six parameters is read with the ranges and offsets given and under D50, as with the seven of the same
    /// values — reported, but drawn the same.
    /// </summary>
    [Fact]
    public void Fb_CieLabWithSixParameters_DrawnAsWithAllSeven()
    {
        var six = JpxDecoder.Decode(FbWrapper("CIELab with six parameters"), long.MaxValue);
        var seven = JpxDecoder.Decode(FbWrapper("CIELab with seven parameters"), long.MaxValue);
        Assert.Equal(seven.Samples, six.Samples);
    }

    /// <summary>
    /// ITU-T T.800, I.5.3.3: a JP2 reader takes the first colour specification, and ignores PREC and APPROX; ISO 32000-2, 7.4.9 lets a later one
    /// stand in where the first cannot be used. Of sYCC with PREC −1 and sRGB with PREC 0 behind it, a JP2 file is drawn and named in sYCC — before
    /// the precedence of ITU-T T.801 counted in a JP2 file too and chose sRGB, where two of the three reference readers take the first (AUS-80;
    /// docs/FEHLERGEDAECHTNIS.md, No. 1547). In a JPX file the precedence counts (<see cref="Fb_ImageInformation_ColourOfTheHighestPrecedence_AsDrawn"/>).
    /// </summary>
    [Fact]
    public void Fb_PlainJp2_TheFirstColourSpecificationCounts_NotThePrecedence()
    {
        var codestream = F2Codestream(new F2Image());
        byte[] file = [.. F2Start, .. F2Box("jp2h", F2Ihdr(8, 4, 3), F2Box("colr", [1, 0xFF, 0], F2Be32(18)), F2Colr(16)), .. F2Box("jp2c", codestream)];
        byte[] sycc = [.. F2Start, .. F2Box("jp2h", F2Ihdr(8, 4, 3), F2Colr(18)), .. F2Box("jp2c", codestream)];
        byte[] srgb = [.. F2Start, .. F2Box("jp2h", F2Ihdr(8, 4, 3), F2Colr(16)), .. F2Box("jp2c", codestream)];
        var drawn = JpxDecoder.Decode(file, long.MaxValue);
        Assert.NotEqual(JpxDecoder.Decode(srgb, long.MaxValue).Samples, JpxDecoder.Decode(sycc, long.MaxValue).Samples);
        Assert.Equal(JpxDecoder.Decode(sycc, long.MaxValue).Samples, drawn.Samples);
        Assert.False(drawn.Truncated);
        Assert.Equal(18, ImageMetadata.FromJpx(file)!.JpxColor);
    }

    /// <summary>
    /// ITU-T T.801, M.11.6: the boxes of the Codestream Header box of a codestream take the place of the defaults of the JP2 Header box. With the
    /// JP2 Header box behind it (M.11.5) the palette of the Codestream Header box is drawn — before the palette read last counted
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1547).
    /// </summary>
    [Fact]
    public void Fb_CodestreamHeader_TakesThePlaceOfTheDefaults_WhereverTheyStand()
    {
        var one = F2Codestream(new F2Image { Components = 1 });
        byte[] own = [.. FbPclr(256, 256), .. FbCmap(0, 1, 2)];
        byte[] defaults = [.. FbPclr(256, 256, shift: 40), .. FbCmap(0, 1, 2)];
        byte[] file = [.. FbJpxStart, .. F2Box("jpch", own), .. F2Box("jp2h", F2Ihdr(8, 4, 1), FbColr(16), defaults), .. F2Box("jp2c", one)];
        byte[] expected = [.. FbJpxStart, .. F2Box("jp2h", F2Ihdr(8, 4, 1), FbColr(16), own), .. F2Box("jp2c", one)];
        byte[] other = [.. FbJpxStart, .. F2Box("jp2h", F2Ihdr(8, 4, 1), FbColr(16), defaults), .. F2Box("jp2c", one)];
        var drawn = JpxDecoder.Decode(file, long.MaxValue);
        Assert.NotEqual(JpxDecoder.Decode(other, long.MaxValue).Samples, JpxDecoder.Decode(expected, long.MaxValue).Samples);
        Assert.Equal(JpxDecoder.Decode(expected, long.MaxValue).Samples, drawn.Samples);
    }
}
