using System.Text;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// ITU-T T.800, I.5.3.1 and A.7.1, ITU-T T.801, M.11: the findings of the readers of part M2f on cleaning the metadata of a JPEG 2000 file
/// that changed the code (docs/FEHLERGEDAECHTNIS.md, No. 1551), built with the files of part f2.
/// </summary>
public sealed partial class M2NormTests
{
    private static byte[] FbXml => F2Box("xml ", "<a>Max Mustermann</a>"u8.ToArray());

    private static byte[] FbLabel(string text) => F2Box("lbl ", Encoding.ASCII.GetBytes(text));

    /// <summary>
    /// A Digital Signature box (ITU-T T.801, M.11.17): an MD5 checksum (Styp 0) of what Ptyp names — 0 all bytes of the file before the box,
    /// 1 the range of OFF and LEN (LEN 0: to the end of the file).
    /// </summary>
    private static byte[] FbSignature(int ptyp, long off = 0, long len = 0) =>
        F2Box("chck", [0, (byte)ptyp], ptyp == 1 ? [.. F2Be32(off >> 32), .. F2Be32(off), .. F2Be32(len >> 32), .. F2Be32(len)] : [], new byte[16]);

    /// <summary>An image header box (ITU-T T.800, I.5.3.1) of the f2 image whose field IPR is <paramref name="ipr"/>.</summary>
    private static byte[] FbHeader(int ipr) => F2Box("ihdr", F2Be32(4), F2Be32(8), F2Be16(3), [7, 7, 0, (byte)ipr]);

    /// <summary>The file of <paramref name="kind"/> and the file cleaning is to give.</summary>
    private static (byte[] With, byte[] Without) FbCleanup(string kind)
    {
        var jp2c = F2Box("jp2c", F2Codestream(new F2Image()));
        byte[] head = [.. F2Start, .. F2Box("jp2h", F2Ihdr(8, 4, 3), F2Colr(16))];
        byte[] File(params byte[][] boxes) => [.. head, .. boxes.SelectMany(b => b)];
        var signature = FbSignature(1).Length;
        switch (kind)
        {
            case "binary filter box":
                return (File(F2Box("bfil", new byte[16], "Max Mustermann"u8.ToArray()), jp2c), File(jp2c));
            case "output profile":
            {
                var profile = ObjectMetadataTests.Profile(("dmnd", "Hersteller Max Mustermann"), ("desc", "Ausgabe"));
                var clean = ObjectMetadata.Icc(profile);
                Assert.NotNull(clean);
                return (File(F2Box("drep", F2Box("gtso", profile)), jp2c), File(F2Box("drep", F2Box("gtso", clean)), jp2c));
            }
            case "rights in the image headers":
            {
                byte[] Jpx(int ipr, params byte[][] boxes) =>
                    [.. F2Start, .. F2Box("jp2h", FbHeader(ipr), F2Colr(16)), .. F2Box("jpch", FbHeader(ipr)), .. boxes.SelectMany(b => b)];
                return (Jpx(1, F2Box("jp2i", "Rechte: Erika Musterfrau"u8.ToArray()), jp2c), Jpx(0, jp2c));
            }
            case "association losing its first box":
                return (File(F2Box("asoc", FbXml, FbLabel("Bild")), jp2c), File(jp2c));
            case "association left with one box":
                return (File(F2Box("asoc", FbLabel("Bild"), FbXml), jp2c), File(jp2c));
            case "association in an association":
                return (File(F2Box("asoc", FbLabel("Bild"), F2Box("asoc", FbXml, FbLabel("Teil"))), jp2c), File(jp2c));
            case "association keeping its first box and another":
                return (File(F2Box("asoc", FbLabel("Bild"), FbXml, FbLabel("Titel")), jp2c), File(F2Box("asoc", FbLabel("Bild"), FbLabel("Titel")), jp2c));
            case "signature of the bytes before it, metadata among them":
                return (File(FbXml, FbSignature(0), jp2c), File(jp2c));
            case "signature of the bytes before it, metadata behind it":
                return (File(FbSignature(0), FbXml, jp2c), File(FbSignature(0), jp2c));
            case "signature of the metadata":
                return (File(FbXml, FbSignature(1, head.Length, FbXml.Length), jp2c), File(jp2c));
            case "signature to the end of the file, metadata behind its start":
                return (File(FbSignature(1, head.Length + signature, 0), jp2c, FbXml), File(jp2c));
            case "signature of a fragment table whose offsets move":
            {
                // the fragment table (ITU-T T.801, M.11.3) points into the media data box behind the metadata: its offset moves back, so the
                // signed bytes change though nothing inside them goes
                var mdat = F2Box("mdat", F2Codestream(new F2Image()));
                byte[] Table(long to) => F2Box("ftbl", F2Box("flst", F2Be16(1), F2Be32(to >> 32), F2Be32(to), F2Be32(mdat.Length - 8), F2Be16(0)));
                var at = head.Length + FbXml.Length + 8;
                var table = Table(at);
                return (File(FbXml, mdat, table, FbSignature(1, at - 8 + mdat.Length, table.Length)), File(mdat, Table(at - FbXml.Length)));
            }
            default:
            {
                // the signature of the codestream box behind the metadata: its bytes move, OFF moves with them
                var at = head.Length + FbXml.Length + signature;
                return (File(FbXml, FbSignature(1, at, jp2c.Length), jp2c), File(FbSignature(1, at - FbXml.Length, jp2c.Length), jp2c));
            }
        }
    }

    /// <summary>
    /// ITU-T T.801, M.11.11, M.11.14, M.11.15.1, M.11.17 and ITU-T T.800, I.5.3.1 with ITU-T T.801, M.11.6 (on the path „Bereinigen“): what
    /// „remove metadata“ leaves is to mean what it says. A Binary Filter box goes (a reader need not read it, M.11.14 — its example is packed
    /// XML); the output profile of a Graphics Technology Standard Output box is cleaned like the profile of a colour box; with every rights box
    /// the field IPR of every image header — of the JP2 Header box and of a Codestream Header box — says 0; an association that loses its first
    /// box or keeps fewer than two goes whole, also from inside another; a Digital Signature box whose bytes change goes — also where only
    /// the offsets of a fragment table in them move —, one whose bytes only move gets its OFF moved, one whose bytes stay stays. Before the binary filter box, the output profile, the IPR of the Codestream Header
    /// box, the associations and the signatures stayed as they were.
    /// </summary>
    [Theory]
    [InlineData("binary filter box")]
    [InlineData("output profile")]
    [InlineData("rights in the image headers")]
    [InlineData("association losing its first box")]
    [InlineData("association left with one box")]
    [InlineData("association in an association")]
    [InlineData("association keeping its first box and another")]
    [InlineData("signature of the bytes before it, metadata among them")]
    [InlineData("signature of the bytes before it, metadata behind it")]
    [InlineData("signature of the metadata")]
    [InlineData("signature to the end of the file, metadata behind its start")]
    [InlineData("signature of a fragment table whose offsets move")]
    [InlineData("signature of the codestream box, metadata before it")]
    public void Fb_Cleanup_Jpx_WhatStaysMeansWhatItSays(string kind)
    {
        var (with, without) = FbCleanup(kind);
        Assert.Equal(without, ObjectMetadata.Jpx(with));
    }

    /// <summary>
    /// ITU-T T.800, A.7.1 (on the path „Bereinigen“): 256 TLM segments of the greatest length list some 8.4 million tile-part lengths for a
    /// codestream of one tile-part. They do not fit it: the comment of the tile-part stays, the one of the main header goes. The cleaner counts
    /// the entries before it takes them and takes little more memory than the file — before it took every entry first, about sixteen times as
    /// much.
    /// </summary>
    [Fact]
    public void Fb_Cleanup_TileLengthsFarMoreThanTileParts_CountedBeforeTaken()
    {
        var image = new F2Image { PartMarkers = _ => F2Seg(0xFF64, [0, 1, .. "Kachel Erika Musterfrau"u8]) };
        image.MainMarkers.Add(F2Seg(0xFF64, [0, 1, .. "Max Mustermann"u8]));
        // Ltlm 65 534: Ztlm, Stlm 0 (no Ttlm, Ptlm of 16 bits) and 32 765 entries
        for (var z = 0; z < 256; z++) image.MainMarkers.Add(F2Seg(0xFF55, [(byte)z, 0, .. new byte[65530]]));
        var file = F2Jp2(F2Codestream(image));
        var before = GC.GetAllocatedBytesForCurrentThread();
        var cleaned = ObjectMetadata.Jpx(file);
        var taken = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.NotNull(cleaned);
        Assert.Equal(-1, cleaned.AsSpan().IndexOf("Mustermann"u8));
        Assert.NotEqual(-1, cleaned.AsSpan().IndexOf("Musterfrau"u8));
        Assert.True(taken < 2L * file.Length, $"{taken} Byte für eine Datei von {file.Length} Byte");
    }
}
