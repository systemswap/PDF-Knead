using System.Buffers.Binary;
using System.Text;
using PdfKnead.Core.Pdf.Filters.Jpx;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// ITU-T T.801, M.9.2 and Table M.14 as Cor.4 gives it, ISO 32000-2, 7.4.9: the findings of the readers of part M2f on the wrapper the PDF/A
/// repair and saving put around a bare codestream (docs/FEHLERGEDAECHTNIS.md, No. 1552).
/// </summary>
public sealed partial class JpxColourTests
{
    /// <summary>The codestream of <paramref name="kind"/> for <see cref="Fb_Wrap_Part2CodestreamOfTheBaseline_NamesFeature72"/>.</summary>
    private static byte[] FbWrapped(string kind)
    {
        const int l = Part2Segments.Level;
        var identity = Part2Segments.Collection([0, 1, 2], [0, 1, 2], 0, 1);
        return kind switch
        {
            "one stage" => Part2Segments.File(Part2Segments.Cbd(0x8003, 0x0B), Part2Segments.Offsets(1, l, l, l), Part2Segments.Mcc(0, identity),
                Part2Segments.Mco(0)),
            // a second stage adds offsets of zero: no codestream of the baseline, which allows one stage (ITU-T T.801, M.9.2.3)
            "two stages" => Part2Segments.File(Part2Segments.Cbd(0x8003, 0x0B), Part2Segments.Offsets(1, l, l, l), Part2Segments.Offsets(2, 0, 0, 0),
                Part2Segments.Mcc(0, identity), Part2Segments.Mcc(1, Part2Segments.Collection([0, 1, 2], [0, 1, 2], 0, 2)), Part2Segments.Mco(0, 1)),
            // one collection whose array of four rows and three columns gives a fourth component, a copy of the first
            _ => Part2Segments.File(Part2Segments.Cbd(0x8004, 0x0B), Part2Segments.Matrix(1, 1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 0, 0),
                Part2Segments.Offsets(1, l, l, l, l), Part2Segments.Mcc(0, Part2Segments.Collection([0, 1, 2], [0, 1, 2, 3], 1, 1)),
                Part2Segments.Mco(0)),
        };
    }

    /// <summary>
    /// ITU-T T.801, M.9.2 (sentence 3) and Table M.14 as Cor.4 gives it (on the paths „PDF/A“ and saving): a bare codestream of Part 2 framed
    /// in a JPX file names feature 72 in the Reader Requirements box where it keeps the restrictions of the JPX baseline (M.9.2.3: one stage
    /// of one array-based irreversible collection), and „jpxb“ in the compatibility list where it has one or three colours; with two stages it
    /// is no codestream of the baseline and names feature 6, without „jpxb“; with four colours CMYK (55) and the codestream feature stand in
    /// two columns. Before every codestream of Part 2 named feature 6.
    /// </summary>
    [TestPdfsTheory]
    [InlineData("one stage", "jpx jpxb", new byte[] { 1, 0x80, 0x80, 0, 1, 0, 72, 0x80, 0, 0 })]
    [InlineData("two stages", "jpx ", new byte[] { 1, 0x80, 0x80, 0, 1, 0, 6, 0x80, 0, 0 })]
    [InlineData("one stage, four colours", "jpx ", new byte[] { 1, 0xC0, 0xC0, 0, 2, 0, 55, 0x80, 0, 72, 0x40, 0, 0 })]
    public void Fb_Wrap_Part2CodestreamOfTheBaseline_NamesFeature72(string kind, string list, byte[] requirements)
    {
        var file = PdfAJpeg2000.Wrap(FbWrapped(kind));
        Assert.NotNull(file);
        var fileType = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(12));
        Assert.Equal("jpx ", Encoding.ASCII.GetString(file, 20, 4));
        Assert.Equal(list, Encoding.ASCII.GetString(file, 28, fileType - 16));
        Assert.Equal("rreq", Encoding.ASCII.GetString(file, 12 + fileType + 4, 4));
        Assert.Equal(requirements, file[(12 + fileType + 8)..(12 + fileType + 8 + requirements.Length)]);
        Assert.Empty(JpxDecoder.Decode(file, long.MaxValue).MissingFeatures);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.9 (sentences 58, 61) and ITU-T T.800, I.5.3.1 (on the paths „PDF/A“ and saving): the wrapper frames one, three or four
    /// colours, and two or four components where the last is the opacity /SMaskInData announces; a codestream of two colours or of more than
    /// four — the examples of 7.4.9 of a colour space no enumerated space matches — stays bare, as stored: the wrapper writes no colour
    /// specification it does not have (S-B B83).
    /// </summary>
    [Theory]
    [InlineData(1, 0, true)]
    [InlineData(2, 0, false)]
    [InlineData(3, 0, true)]
    [InlineData(4, 0, true)]
    [InlineData(5, 0, false)]
    [InlineData(2, 1, true)]
    [InlineData(4, 2, true)]
    [InlineData(5, 1, false)]
    public void Fb_Wrap_TwoOrMoreThanFourColours_StayBare(int components, int opacity, bool wrapped)
    {
        var cs = JpxRobustTests.Codestream(0, 64, 64, components, 1, 0, 1, 0);
        Assert.Equal(wrapped, PdfAJpeg2000.Wrap(cs, opacity) is not null);
    }
}
