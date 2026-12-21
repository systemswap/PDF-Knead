using System.Text;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Security;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list b1: ISO 32000-2, 7.4.2 (ASCIIHexDecode), 7.4.3 (ASCII85Decode) and 7.4.5 (RunLengthDecode) — written from
/// the sentences of the standard. The streams under test hang in the catalogue's /Extra, away from content and images, so that only the
/// general way of the writer acts on them.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    /// <summary>Text of 130 bytes with runs and repetitions: RunLength codes it in runs, Flate packs it far smaller than ASCII or RunLength.</summary>
    private static readonly byte[] B1Plain =
        Encoding.ASCII.GetBytes(new string('A', 30) + string.Concat(Enumerable.Repeat("0123456789", 7)) + new string('B', 30));

    /// <summary>A one-page file whose catalogue names the given streams in /Extra (objects 4 on).</summary>
    private static byte[] B1File(params (string Dictionary, byte[] Data)[] streams)
    {
        var extra = string.Join(" ", streams.Select((_, i) => $"{i + 4} 0 R"));
        return DocumentStructureNormTests.FileOf(
        [
            $"<< /Type /Catalog /Pages 2 0 R /Extra [{extra}] >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>",
            .. streams.Select(s => $"<< {s.Dictionary} /Length {s.Data.Length} >>\nstream\n{Encoding.Latin1.GetString(s.Data)}\nendstream"),
        ]);
    }

    private static PdfStream B1Extra(PdfDocument doc, int index) =>
        Assert.IsType<PdfStream>(doc.Catalog!.GetArray(PdfName.Get("Extra"))!.Get(index));

    private static byte[] B1Save(PdfDocument doc, PdfSaveOptions options, IReadOnlyList<PageItem>? pages = null)
    {
        using var output = new MemoryStream();
        PdfWriter.Write(doc, pages ?? PageItem.From(doc), output, options);
        return output.ToArray();
    }

    private static readonly PdfSaveOptions[] B1SaveAndCompress =
    [
        new PdfSaveOptions(),
        new PdfSaveOptions { Compression = CompressionSettings.For(CompressionPreset.Lossless) },
    ];

    /// <summary>
    /// RunLength as ISO 32000-2, 7.4.5 describes it: a run of 2 to 128 equal bytes as 257 − n and the byte, other bytes as literal runs of
    /// up to 128 with n − 1 in front, the end code 128 last.
    /// </summary>
    private static byte[] B1RunLength(byte[] data, bool end = true)
    {
        var output = new List<byte>();
        var i = 0;
        while (i < data.Length)
        {
            var run = 1;
            while (i + run < data.Length && run < 128 && data[i + run] == data[i]) run++;
            if (run >= 2)
            {
                output.Add((byte)(257 - run));
                output.Add(data[i]);
                i += run;
                continue;
            }
            var start = i;
            while (i < data.Length && i - start < 128 && !(i + 1 < data.Length && data[i + 1] == data[i])) i++;
            if (i == start) i++;
            output.Add((byte)(i - start - 1));
            output.AddRange(data[start..i]);
        }
        if (end) output.Add(128);
        return [.. output];
    }

    // ------------------------------------------------------------ 7.4.2 ASCIIHexDecode

    /// <summary>
    /// ISO 32000-2, 7.4.2, sentences 1, 2 and 5–9 (side Fremdes): the data of ASCIIHexDecode are hexadecimal digits and white space up to „&gt;“;
    /// any other character is an error. A stream with a foreign character among its digits, saved and saved with compression, keeps its
    /// stored bytes and its filter unchanged — the same stream without the foreign character is repacked when compressing, so the writer
    /// would have acted on it.
    /// </summary>
    [Fact]
    public void B1_AsciiHexWithAForeignCharacter_SavedAndCompressed_StoredBytesUnchanged()
    {
        var hex = Convert.ToHexString(B1Plain);
        var whole = Encoding.ASCII.GetBytes(hex + ">");
        var damaged = Encoding.ASCII.GetBytes(hex[..100] + "X" + hex[100..] + ">");
        using var doc = PdfDocument.Open(B1File(("/Filter /ASCIIHexDecode", whole), ("/Filter /ASCIIHexDecode", damaged)));
        Assert.True(doc.DecodeStream(B1Extra(doc, 1)).Truncated);

        foreach (var options in B1SaveAndCompress)
        {
            using var copy = PdfDocument.Open(B1Save(doc, options));
            Assert.Equal(B1Plain, copy.DecodeStream(B1Extra(copy, 0)).Data);
            if (options.Compression is not null)
                Assert.NotEqual("ASCIIHexDecode", StreamFilters.Chain(B1Extra(copy, 0).Dictionary).FirstOrDefault().Name);
            var kept = B1Extra(copy, 1);
            Assert.Equal(["ASCIIHexDecode"], StreamFilters.Chain(kept.Dictionary).Select(f => f.Name));
            Assert.Equal(damaged, copy.GetRawStreamData(kept));
        }
    }

    // ------------------------------------------------------------ 7.4.3 ASCII85Decode

    /// <summary>
    /// ISO 32000-2, 7.4.3, sentences 1–4, the corrected sentence after 4, 5, 18 and 19 (side Fremdes): ASCII85 data are the characters „!“ to
    /// „u“, „z“ for a whole group of zeros, white space and the end „~&gt;“; a group standing for more than 2³² − 1 is an error. A stream with
    /// such a group („uuuuu“) among its groups, saved and saved with compression, keeps its stored bytes and its filter unchanged — the same
    /// stream without that group is repacked when compressing.
    /// </summary>
    [Fact]
    public void B1_DamagedAscii85_SavedAndCompressed_StoredBytesUnchanged()
    {
        var text = Encoding.ASCII.GetString(Ascii85.Encode(B1Plain)).Replace("\n", "");
        Assert.DoesNotContain('z', text);
        var whole = Encoding.ASCII.GetBytes(text);
        var damaged = Encoding.ASCII.GetBytes(text[..50] + "uuuuu" + text[50..]);
        using var doc = PdfDocument.Open(B1File(("/Filter /ASCII85Decode", whole), ("/Filter /ASCII85Decode", damaged)));
        Assert.True(doc.DecodeStream(B1Extra(doc, 1)).Truncated);

        foreach (var options in B1SaveAndCompress)
        {
            using var copy = PdfDocument.Open(B1Save(doc, options));
            Assert.Equal(B1Plain, copy.DecodeStream(B1Extra(copy, 0)).Data);
            if (options.Compression is not null)
                Assert.NotEqual("ASCII85Decode", StreamFilters.Chain(B1Extra(copy, 0).Dictionary).FirstOrDefault().Name);
            var kept = B1Extra(copy, 1);
            Assert.Equal(["ASCII85Decode"], StreamFilters.Chain(kept.Dictionary).Select(f => f.Name));
            Assert.Equal(damaged, copy.GetRawStreamData(kept));
        }
    }

    /// <summary>
    /// ISO 32000-2, 7.4.3, sentences 6–17 (side Schreiben, Fall): four zero bytes of a whole group are written as „z“, a last group of n bytes
    /// as n + 1 characters (a last group of zero bytes is no whole group, so not „z“), and „~&gt;“ follows the last group. PDF-Knead's encoder
    /// over 70 to 80 groups of zeros followed by a last group of one, two or three zero bytes: one „z“ per whole group, the last group as two to
    /// four „!“, „~&gt;“ directly behind it — also where the line reaches 75 characters there.
    /// </summary>
    [Fact]
    public void B1_Ascii85Encoder_ZeroGroupsAndALastGroupOfZeros_LastGroupAsCharactersAndTheEndDirectlyBehind()
    {
        for (var zeros = 70; zeros <= 80; zeros++)
            for (var rest = 1; rest <= 3; rest++)
            {
                var data = new byte[zeros * 4 + rest];
                var text = Encoding.ASCII.GetString(Ascii85.Encode(data));
                Assert.Equal(new string('z', zeros) + new string('!', rest + 1) + "~>", text.Replace("\n", ""));
                Assert.False(text[^3] == '\n', $"Zeilenende vor dem Ende ({zeros} Gruppen, Rest {rest})");
                var truncated = false;
                Assert.Equal(data, Ascii85.Decode(Encoding.ASCII.GetBytes(text), ref truncated));
                Assert.False(truncated);
            }
    }

    // ------------------------------------------------------------ 7.4.5 RunLengthDecode

    /// <summary>
    /// ISO 32000-2, 7.4.5, sentences 1–6 (side Fremdes and Geltung): RunLength data are runs, each a length byte followed by 1 to 128 bytes to
    /// copy or one byte to repeat 2 to 128 times, ended by the code 128. A whole RunLength stream and a damaged one (a literal run that claims
    /// more bytes than the data hold) on the ways of the writer — saving, saving as PDF 1.4 and as PDF 2.0, compressing, flattening, cleaning
    /// up, accessibility settings, protecting and then unlocking, pages twice and merged with another document, appending: the whole stream
    /// reads as the same data, the damaged one keeps its stored bytes and its filter.
    /// </summary>
    [Theory]
    [InlineData("speichern")]
    [InlineData("fassung14")]
    [InlineData("fassung20")]
    [InlineData("komprimieren")]
    [InlineData("flachlegen")]
    [InlineData("bereinigen")]
    [InlineData("barrierefreiheit")]
    [InlineData("schuetzen")]
    [InlineData("entsperren")]
    [InlineData("seiten")]
    [InlineData("zusammenfuehren")]
    [InlineData("anhaengen")]
    public void B1_RunLength_OnTheWritersWays_WholeTheSameData_DamagedTheSameBytes(string way)
    {
        var whole = B1RunLength(B1Plain);
        byte[] damaged = [.. B1RunLength(B1Plain, end: false), 0x7F, (byte)'x', (byte)'y'];
        Assert.True(damaged.Length >= 64);
        var truncated = false;
        Assert.Equal(B1Plain, RunLength.Decode(whole, ref truncated));
        Assert.False(truncated);
        using var doc = PdfDocument.Open(B1File(("/Filter /RunLengthDecode", whole), ("/Filter /RunLengthDecode", damaged)));
        Assert.True(doc.DecodeStream(B1Extra(doc, 1)).Truncated);

        byte[] saved;
        string? password = null;
        switch (way)
        {
            case "schuetzen":
                saved = B1Save(doc, new PdfSaveOptions { Protection = new PdfProtection("geheim", "Besitzer", PdfPermissions.All) });
                password = "geheim";
                break;
            case "entsperren":
                using (var locked = PdfDocument.Open(B1Save(doc, new PdfSaveOptions { Protection = new PdfProtection("geheim", "Besitzer", PdfPermissions.All) }), "Besitzer"))
                    saved = B1Save(locked, new PdfSaveOptions { KeepEncryption = false });
                break;
            case "seiten":
                saved = B1Save(doc, new PdfSaveOptions(), [.. PageItem.From(doc), .. PageItem.From(doc)]);
                break;
            case "zusammenfuehren":
                using (var other = PdfDocument.Open(TestPdf.Simple(2).Build()))
                    saved = B1Save(doc, new PdfSaveOptions(), [.. PageItem.From(doc), .. PageItem.From(other)]);
                break;
            case "anhaengen":
                var update = new IncrementalUpdate(doc);
                update.Add(TestPdf.Dict(("Type", TestPdf.N("Beispiel"))));
                using (var output = new MemoryStream())
                {
                    update.WriteTo(output);
                    saved = output.ToArray();
                }
                break;
            default:
                saved = B1Save(doc, way switch
                {
                    "fassung14" => new PdfSaveOptions { Version = PdfVersion.V14 },
                    "fassung20" => new PdfSaveOptions { Version = PdfVersion.V20 },
                    "komprimieren" => new PdfSaveOptions { Compression = CompressionSettings.For(CompressionPreset.Lossless) },
                    "flachlegen" => new PdfSaveOptions { Flatten = true },
                    "bereinigen" => new PdfSaveOptions { Cleanup = CleanupItems.Metadata | CleanupItems.Scripts | CleanupItems.Thumbnails },
                    "barrierefreiheit" => new PdfSaveOptions { DocumentTitle = "Beispiel", DocumentLanguage = "de-DE" },
                    _ => new PdfSaveOptions(),
                });
                break;
        }

        using var copy = PdfDocument.Open(saved, password);
        var read = copy.DecodeStream(B1Extra(copy, 0));
        Assert.Equal(B1Plain, read.Data);
        Assert.False(read.Truncated);
        var kept = B1Extra(copy, 1);
        Assert.Equal(["RunLengthDecode"], StreamFilters.Chain(kept.Dictionary).Select(f => f.Name));
        Assert.Equal(damaged, copy.GetRawStreamData(kept));
    }
}
