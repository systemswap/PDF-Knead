using System.Reflection;
using System.Text;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Security;
using PdfKnead.Core.Pdf.Text;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Rendering;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package v1: the sentences of ISO 32000-2, 7.4.1 and 7.4.4.4 about where the filters and their parameters of a
/// stream stand, and the sentences of RFC 1951, 3.2.7 and 3.3 about code lengths run-length coded across both alphabets and about blocks of
/// any size. The deflate data are built bit by bit after RFC 1951, 3.2, with the helpers of package a2.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ ISO 32000-2, 7.4.1: /Filter, /F and /DecodeParms

    /// <summary>
    /// ISO 32000-2, 7.4.1, sentence 7 (side Schreiben, Gegenfall): the filters of a stream are named by /Filter — by /FFilter only where the
    /// stream is external. An /F holding a name is the abbreviation of /Filter and names no external file (S-A A181), so such a stream is part
    /// of the file: saved with a password (AES-256 from PDF 1.7, RC4 of 128 bits up to 1.5) its data are encrypted like those of any other
    /// stream, the copy names the filter as /Filter, and the page reads with the password as it did before.
    /// </summary>
    [Theory]
    [InlineData("1.7", PdfCipher.Aes256)]
    [InlineData("1.5", PdfCipher.Rc4)]
    public void V1FilterNamedWithF_SavedWithAPassword_EncryptedAndNamedAsFilter(string version, PdfCipher expected)
    {
        var content = "0 0 1 rg 20 20 300 300 re f BT /F1 24 Tf 72 700 Td (Nur Text) Tj ET"u8.ToArray();
        var packed = TestPdf.FlateStream(content).RawData!;
        var pdf = TestPdf.Simple(1);
        pdf.Replace(4, new PdfStream(TestPdf.Dict(("F", TestPdf.N("Fl"))), packed));
        using var doc = PdfDocument.Open(pdf.Build());
        Assert.Equal(content, doc.DecodeStream((PdfStream)doc.GetObject(4)).Data);

        using var output = new MemoryStream();
        PdfWriter.Write(doc, PageItem.From(doc), output,
            new PdfSaveOptions { Version = version, Protection = new PdfProtection("geheim", "Besitzer", PdfPermissions.All) });
        using var saved = PdfDocument.Open(output.ToArray(), "geheim");
        Assert.Equal(expected, saved.Security!.StreamCipher);
        var written = (PdfStream)saved.Pages[0].Dictionary.Get(PdfName.Contents);
        Assert.Null(written.Dictionary.GetRaw(PdfName.F));
        Assert.Equal("FlateDecode", written.Dictionary.GetName(PdfName.Filter)?.Value);
        var stored = saved.StoredStreamData(written).ToArray();
        Assert.True(stored.AsSpan().IndexOf(packed) < 0, "die gepackten Daten stehen unverschlüsselt in der Kopie");
        Assert.NotEqual(saved.GetRawStreamData(written), stored);
        Assert.Equal(content, saved.DecodeStream(written).Data);
        Assert.Contains("Nur Text", PageText.Create(PageInterpreter.BuildText(saved, saved.Pages[0])).Text);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.1, sentence 7 (side Lesen, Fall): a reader takes the filters from /Filter, and an /F holding a name stands for it
    /// (S-A A181) — the data of such a stream lie in the file and are encrypted with it. An encrypted file (AES-256, RC4 of 128 bits) whose
    /// page content names its filter only under /F: the stream is decrypted and then decoded with that filter, the page is drawn and its text
    /// read, and nothing is reported as damaged.
    /// </summary>
    [Theory]
    [InlineData(PdfCipher.Aes256)]
    [InlineData(PdfCipher.Rc4)]
    public void V1FilterNamedWithF_InAnEncryptedFile_DecryptedDecodedAndShown(PdfCipher cipher)
    {
        var content = "0 0 1 rg 0 0 595 842 re f BT /F1 24 Tf 72 700 Td (Nur Text) Tj ET"u8.ToArray();
        var pdf = TestPdf.Simple(1);
        pdf.Replace(4, new PdfStream(TestPdf.Dict(("F", TestPdf.N("Fl"))), TestPdf.FlateStream(content).RawData!));
        using var doc = PdfDocument.Open(pdf.Build(cipher: cipher, user: "geheim"), "geheim");
        var stream = (PdfStream)doc.GetObject(4);
        Assert.NotEqual(content, doc.StoredStreamData(stream).ToArray());
        var decoded = doc.DecodeStream(stream);
        Assert.Equal(content, decoded.Data);
        Assert.False(decoded.Truncated);

        var page = doc.Pages[0];
        var list = PageInterpreter.Build(doc, page);
        using (var bitmap = SkiaRenderer.RenderPage(list, doc, page, 1, new ImageCache()))
            Assert.True(bitmap.GetPixel(300, 400) is { Blue: > 200, Red: < 60 }, "die Seite wird nicht gezeichnet");
        Assert.Contains("Nur Text", PageText.Create(PageInterpreter.BuildText(doc, page)).Text);
        Assert.Empty(doc.Problems);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.1, sentences 8 and 9 (side Schreiben, Gegenfall): the filters of a stream stand in order in /Filter and their
    /// parameters in /DecodeParms. An update to a file without the comment line of binary bytes puts /ASCII85Decode in front of them, and a
    /// stream whose parameters stand under the abbreviation /DP keeps them, as a reader takes them (S-A A181): the data read back as they were
    /// handed in.
    /// </summary>
    [Fact]
    public void V1Update_StreamWithParametersUnderDp_DataReadAsHandedIn()
    {
        var samples = V1Samples(8, 4);
        var packed = A13Zlib(V1PngUpRows(samples, 8));
        var stream = new PdfStream(TestPdf.Dict(("Filter", TestPdf.N("FlateDecode")),
            ("DP", TestPdf.Dict(("Predictor", PdfInteger.Of(12)), ("Columns", PdfInteger.Of(8))))), packed);
        using var appended = V1Appended(stream, out var written, out var updateBytes);
        Assert.DoesNotContain(updateBytes, b => b >= 128);
        var chain = StreamFilters.Chain(written.Dictionary);
        Assert.Equal(["ASCII85Decode", "FlateDecode"], chain.Select(f => f.Name));
        Assert.Equal(12, chain[^1].Parms?.GetInteger(PdfName.Get("Predictor")));
        Assert.Equal(samples, appended.GetStreamData(written));
    }

    /// <summary>
    /// ISO 32000-2, 7.4.1, sentences 8 and 9 (side Schreiben, Gegenfall): the same stream, but with its filter under the abbreviation /F,
    /// which stands for /Filter where that is absent (S-A A181). The update puts /ASCII85Decode in front of it, and the data read back as they
    /// were handed in.
    /// </summary>
    [Fact]
    public void V1Update_StreamWithItsFilterUnderF_DataReadAsHandedIn()
    {
        var samples = V1Samples(8, 4);
        var packed = A13Zlib(V1PngUpRows(samples, 8));
        var stream = new PdfStream(TestPdf.Dict(("F", TestPdf.N("Fl")),
            ("DP", TestPdf.Dict(("Predictor", PdfInteger.Of(12)), ("Columns", PdfInteger.Of(8))))), packed);
        using var appended = V1Appended(stream, out var written, out var updateBytes);
        Assert.DoesNotContain(updateBytes, b => b >= 128);
        var chain = StreamFilters.Chain(written.Dictionary);
        Assert.Equal(["ASCII85Decode", "FlateDecode"], chain.Select(f => f.Name));
        Assert.Equal(12, chain[^1].Parms?.GetInteger(PdfName.Get("Predictor")));
        Assert.Equal(samples, appended.GetStreamData(written));
    }

    /// <summary>
    /// ISO 32000-2, 7.4.1, sentences 8 and 9 (side Schreiben, Fall): two or more filters form a pipeline, and the data pass through them in
    /// the order given; the parameters belong to them one by one. An update to a file without the comment line of binary bytes adds a stream
    /// with Flate and a PNG predictor under /DecodeParms and one with two filters and an array of parameters: /ASCII85Decode stands in front
    /// of each chain with a null object in front of each list of parameters, the order of the others is kept, and both streams read back as
    /// they were handed in.
    /// </summary>
    [Fact]
    public void V1Update_ChainsAndTheirParameters_KeptInOrder()
    {
        var samples = V1Samples(8, 4);
        var packed = A13Zlib(V1PngUpRows(samples, 8));
        var parms = TestPdf.Dict(("Predictor", PdfInteger.Of(12)), ("Columns", PdfInteger.Of(8)));
        var flate = new PdfStream(TestPdf.Dict(("Filter", TestPdf.N("FlateDecode")), ("DecodeParms", parms)), packed);
        var twice = new PdfStream(TestPdf.Dict(
            ("Filter", new PdfArray([TestPdf.N("ASCIIHexDecode"), TestPdf.N("FlateDecode")])),
            ("DecodeParms", new PdfArray([PdfNull.Instance, parms]))),
            Encoding.ASCII.GetBytes(Convert.ToHexString(packed) + ">"));

        var file = V1FileWithoutBinaryComment();
        byte[] updated;
        PdfObjectId first, second;
        using (var doc = PdfDocument.Open(file))
        {
            var update = new IncrementalUpdate(doc);
            var one = update.Add(flate);
            var two = update.Add(twice);
            (first, second) = (one.Id, two.Id);
            var catalog = IncrementalParts.Copy(doc.Catalog!);
            catalog.Set(PdfName.Get("Daten"), new PdfArray([one, two]));
            update.Replace(((PdfReference)doc.Trailer.GetRaw(PdfName.Root)!).Id, catalog);
            using var output = new MemoryStream();
            update.WriteTo(output);
            updated = output.ToArray();
        }
        Assert.DoesNotContain(updated.AsSpan(file.Length).ToArray(), b => b >= 128);

        using var appended = PdfDocument.Open(updated);
        Assert.False(appended.WasRepaired);
        var flateWritten = (PdfStream)appended.Resolve(first);
        var twiceWritten = (PdfStream)appended.Resolve(second);
        var flateChain = StreamFilters.Chain(flateWritten.Dictionary);
        var twiceChain = StreamFilters.Chain(twiceWritten.Dictionary);
        Assert.Equal(["ASCII85Decode", "FlateDecode"], flateChain.Select(f => f.Name));
        Assert.Equal(["ASCII85Decode", "ASCIIHexDecode", "FlateDecode"], twiceChain.Select(f => f.Name));
        Assert.Null(flateChain[0].Parms);
        Assert.Null(twiceChain[0].Parms);
        Assert.Null(twiceChain[1].Parms);
        Assert.Equal(12, flateChain[^1].Parms?.GetInteger(PdfName.Get("Predictor")));
        Assert.Equal(12, twiceChain[^1].Parms?.GetInteger(PdfName.Get("Predictor")));
        Assert.Equal(samples, appended.GetStreamData(flateWritten));
        Assert.Equal(samples, appended.GetStreamData(twiceWritten));
    }

    // ------------------------------------------------------------ ISO 32000-2, 7.4.4.4: the tag of a short last row

    /// <summary>
    /// ISO 32000-2, 7.4.4.4, sentence 30 with Table 9 (side Lesen, Gegenfall): every row of PNG-filtered data begins with the tag of its
    /// filter, and Table 9 assigns 0 to 4 only. A last row the data do not fill, carrying a tag of 7 or of 255, keeps its bytes as they are
    /// and makes the stream damaged — the rule of S-A A118 for every full row — and the whole stream and the row reader of a grey image read
    /// it alike.
    /// </summary>
    [Theory]
    [InlineData(7)]
    [InlineData(255)]
    public void V1PredictorTagOutsideTable9_OnAShortLastRow_DataAsTheyAre_Damage(int tag)
    {
        const int width = 8, rows = 3, lastBytes = 3;
        var samples = V1Samples(width, rows);
        // two full rows with the tag „None“ and a short last row with a tag Table 9 does not assign: the bytes are those of the samples
        var encoded = new byte[2 * (width + 1) + 1 + lastBytes];
        for (var y = 0; y < 2; y++) samples.AsSpan(y * width, width).CopyTo(encoded.AsSpan(y * (width + 1) + 1));
        encoded[2 * (width + 1)] = (byte)tag;
        samples.AsSpan(2 * width, lastBytes).CopyTo(encoded.AsSpan(2 * (width + 1) + 1));
        var expected = samples.AsSpan(0, 2 * width + lastBytes).ToArray();
        var zlib = A13Zlib(encoded);

        using var doc = PdfDocument.Open(DocumentStructureNormTests.FileOf(
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>",
            "<< /Length 0 >>\nstream\n\nendstream",
            $"<< /Type /XObject /Subtype /Image /Width {width} /Height {rows} /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode " +
            $"/DecodeParms << /Predictor 12 /Columns {width} >> /Length {zlib.Length} >>\nstream\n{Encoding.Latin1.GetString(zlib)}\nendstream"));
        var read = new byte[rows * width];
        using (var reader = Assert.IsType<ImageRows>(ImageRows.Open(doc, Assert.IsType<PdfStream>(doc.GetObject(5)), width)))
        {
            for (var y = 0; y < rows; y++) Assert.True(reader.Read(read.AsSpan(y * width, width)));
            Assert.Equal([.. expected, .. new byte[width - lastBytes]], read);
            Assert.True(reader.Truncated, "die Bildzeilen melden keinen Schaden");
        }

        var whole = StreamFilters.Decode(zlib, TestPdf.Dict(("Filter", TestPdf.N("FlateDecode")),
            ("DecodeParms", TestPdf.Dict(("Predictor", PdfInteger.Of(12)), ("Columns", PdfInteger.Of(width))))));
        Assert.Equal(expected, whole.Data);
        Assert.True(whole.Truncated, "der ganze Strom meldet keinen Schaden");
    }

    // ------------------------------------------------------------ RFC 1951, 3.2.7 and 3.3

    /// <summary>
    /// RFC 1951, 3.2.7, sentences 20 and 21 (side Lesen, Fall): the lengths of both alphabets are one sequence, so a run of the code length
    /// codes may begin among the lengths of the literal/length alphabet and end among those of the distance alphabet. A foreign dynamic block
    /// whose run of zeros (symbol 18) or whose run of repeats (symbol 16) reaches over that boundary, with literals and a back reference
    /// behind it: the filter, whole and from a rented buffer, gives the data, without damage.
    /// </summary>
    [Theory]
    [InlineData("Nullen")]
    [InlineData("Wiederholung")]
    public void V1CodeLengthRunAcrossBothAlphabets_ReadWithoutDamage(string kind)
    {
        var lit = new byte[286];
        byte[] dist;
        (int Symbol, int Extra)[] runs;
        A2Step[] steps;
        byte[] expected;
        if (kind == "Nullen")
        {
            // „a“, „b“, the end and the length code 257 with two bits each; one distance code of one bit (RFC 1951, 3.2.7, sentence 10)
            lit['a'] = lit['b'] = lit[256] = lit[257] = 2;
            dist = [0, 1];
            // 29 zeros from the last literal/length lengths into the first distance length, in one symbol 18
            runs = [(18, 86), (2, 0), (2, 0), (18, 127), (18, 8), (2, 0), (2, 0), (18, 18), (1, 0)];
            steps = [A2Literal('a'), A2Literal('b'), A2Copy(3, 2)];
            expected = "ababa"u8.ToArray();
        }
        else
        {
            // „a“, the end and the length codes 284 and 285 with two bits each; four distance codes of two bits
            lit['a'] = lit[256] = lit[284] = lit[285] = 2;
            dist = [2, 2, 2, 2];
            // five lengths of two from the last literal/length length into all four distance lengths, in one symbol 16
            runs = [(18, 86), (2, 0), (18, 127), (18, 9), (2, 0), (18, 16), (2, 0), (16, 2)];
            steps = [A2Literal('a'), A2Copy(258, 1)];
            expected = [.. Enumerable.Repeat((byte)'a', 259)];
        }
        var across = V1RunAcrossTheBoundary(runs, lit.Length);
        Assert.Equal(kind == "Nullen" ? 18 : 16, across.Symbol);

        var bits = new A2Bits();
        V1DynamicBlockWithRuns(bits, lit, dist, runs, steps);
        A2DecodedWholeWithoutDamage(A2Zlib(bits.ToArray(), expected), expected);
    }

    /// <summary>
    /// RFC 1951, 3.2.7, sentence 20 with sentence 21 (side Schreiben, Fall): the packer writes the code lengths of both alphabets as one
    /// sequence, so a run of zeros (17, 18) or of repeats (16) reaches from the last literal/length lengths into the first distance lengths.
    /// Lengths that end in zeros and begin with a zero give a run of 18 across the boundary; lengths whose last literal/length values equal
    /// the first distance values give a run of 16 across it. Expanded after the rules of the section, the symbols with their extra bits give
    /// back the HLIT + 257 and HDIST + 1 code lengths.
    /// </summary>
    [Theory]
    [InlineData("Nullen", 18, 8)]
    [InlineData("gleiche Längen", 16, 3)]
    public void V1RunLengths_AcrossBothAlphabets(string kind, int symbol, int extra)
    {
        var runLengths = typeof(StrongDeflate).GetMethod("RunLengths", BindingFlags.NonPublic | BindingFlags.Static)!.CreateDelegate<A2RunLengthsFn>();
        var lit = new byte[286];
        var dist = new byte[30];
        lit[100] = 5;
        if (kind == "Nullen")
        {
            // the literal/length lengths end in zeros (up to 256), and the first distance length is zero as well
            dist[1] = 4;
        }
        else
        {
            for (var s = 252; s <= 256; s++) lit[s] = 5;
            for (var s = 0; s < 4; s++) dist[s] = 5;
        }
        var symbols = new byte[316];
        var extras = new byte[316];
        var count = runLengths(lit, dist, symbols, extras, out var hlit, out var hdist);
        Assert.Equal(257, hlit);
        Assert.Equal(kind == "Nullen" ? 2 : 4, hdist);

        (int Symbol, int Extra)[] runs = [.. Enumerable.Range(0, count).Select(i => ((int)symbols[i], (int)extras[i]))];
        Assert.Equal((symbol, extra), V1RunAcrossTheBoundary(runs, hlit));
        Assert.Equal<byte>([.. lit[..hlit], .. dist[..hdist]], V1Expanded(runs));
    }

    /// <summary>
    /// RFC 1951, 3.3, sentence 4 (side Lesen, Fall): a decompressor takes a block of any size, however large. A zlib stream holding one
    /// single block with the fixed codes — its first bit says it is the last one — whose data are more than three megabytes: read as the
    /// content of a page, whole and from a rented buffer, it gives every byte, without damage.
    /// </summary>
    [Fact]
    public void V1SingleBlockOfSeveralMegabytes_ReadWithoutDamage()
    {
        const int copies = 13000;
        var expected = new byte[1 + 258 * copies];
        expected.AsSpan().Fill((byte)'A');
        var bits = new A2Bits();
        A2HuffmanBlock(bits, true, null, null, [A2Literal('A'), .. Enumerable.Repeat(A2Copy(258, 1), copies)]);
        var deflate = bits.ToArray();
        Assert.Equal(1, deflate[0] & 1);   // BFINAL of the first block: there is no second one
        var zlib = A2Zlib(deflate, expected);

        var pdf = TestPdf.Simple(1);
        pdf.Replace(4, new PdfStream(TestPdf.Dict(("Filter", TestPdf.N("FlateDecode"))), zlib));
        using var doc = PdfDocument.Open(pdf.Build());
        var stream = (PdfStream)doc.GetObject(4);
        var whole = doc.DecodeStream(stream);
        Assert.Equal(expected.Length, whole.Data.Length);
        Assert.True(whole.Data.AsSpan().IndexOfAnyExcept((byte)'A') < 0, "andere Bytes im ganzen Strom");
        using (var pooled = doc.DecodeStreamPooled(stream))
        {
            Assert.Equal(expected.Length, pooled.Length);
            Assert.True(pooled.Span.IndexOfAnyExcept((byte)'A') < 0, "andere Bytes im Leihpuffer");
        }
        Assert.Empty(doc.Problems);
    }

    // ------------------------------------------------------------ helpers of package v1

    /// <summary>Pseudo-random samples of <paramref name="rows"/> rows of <paramref name="width"/> bytes.</summary>
    private static byte[] V1Samples(int width, int rows)
    {
        var samples = new byte[width * rows];
        new Random(741).NextBytes(samples);
        return samples;
    }

    /// <summary>Rows of samples with the PNG row filter „Up“ (tag 2, ISO 32000-2, 7.4.4.4, Table 9): each row its tag and its differences.</summary>
    private static byte[] V1PngUpRows(byte[] samples, int width)
    {
        var rows = samples.Length / width;
        var output = new byte[rows * (width + 1)];
        for (var y = 0; y < rows; y++)
        {
            output[y * (width + 1)] = 2;
            for (var x = 0; x < width; x++)
                output[y * (width + 1) + 1 + x] = (byte)(samples[y * width + x] - (y > 0 ? samples[(y - 1) * width + x] : 0));
        }
        return output;
    }

    /// <summary>
    /// A file without the comment line of binary bytes behind its header (ISO 32000-2, 7.5.2): the bytes of the line are replaced by letters,
    /// so every offset of the file stays where it was.
    /// </summary>
    private static byte[] V1FileWithoutBinaryComment()
    {
        var file = TestPdf.Simple(1).Build();
        var at = Encoding.Latin1.GetString(file, 0, 32).IndexOf("\n%", StringComparison.Ordinal) + 2;
        for (var i = 0; i < 4; i++) file[at + i] = (byte)'A';
        return file;
    }

    /// <summary>
    /// Appends an update holding <paramref name="stream"/> to a file without the comment line of binary bytes and opens the result.
    /// </summary>
    /// <param name="stream">The stream the update adds; the catalogue of the update names it.</param>
    /// <param name="written">The stream as the appended file holds it.</param>
    /// <param name="updateBytes">The bytes the update added behind the original file.</param>
    /// <returns>The appended document.</returns>
    private static PdfDocument V1Appended(PdfStream stream, out PdfStream written, out byte[] updateBytes)
    {
        var file = V1FileWithoutBinaryComment();
        byte[] updated;
        PdfObjectId id;
        using (var doc = PdfDocument.Open(file))
        {
            Assert.False(doc.WasRepaired);
            var update = new IncrementalUpdate(doc);
            var added = update.Add(stream);
            id = added.Id;
            var catalog = IncrementalParts.Copy(doc.Catalog!);
            catalog.Set(PdfName.Get("Daten"), added);
            update.Replace(((PdfReference)doc.Trailer.GetRaw(PdfName.Root)!).Id, catalog);
            using var output = new MemoryStream();
            update.WriteTo(output);
            updated = output.ToArray();
        }
        updateBytes = updated.AsSpan(file.Length).ToArray();
        var appended = PdfDocument.Open(updated);
        Assert.False(appended.WasRepaired);
        written = (PdfStream)appended.Resolve(id);
        return appended;
    }

    /// <summary>
    /// A dynamic block (RFC 1951, 3.2.7) whose code lengths are given as run-length symbols: expanded they must be the code lengths of both
    /// alphabets as one sequence, so a run may cross their boundary. The code of the code lengths is complete, then the steps and the end of
    /// the block follow (as in <c>A2HuffmanBlock</c>, which writes every length as its own symbol).
    /// </summary>
    private static void V1DynamicBlockWithRuns(A2Bits bits, byte[] lit, byte[] dist, (int Symbol, int Extra)[] runs, IEnumerable<A2Step> steps)
    {
        Assert.Equal<byte>([.. lit, .. dist], V1Expanded(runs));
        bits.Value(1, 1);   // the last block
        bits.Value(2, 2);   // dynamic codes
        var used = runs.Select(r => (byte)r.Symbol).Distinct().Order().ToList();
        if (used.Count == 1) used.Add((byte)(used[0] == 0 ? 1 : 0));
        var k = 0;
        while (1 << k < used.Count) k++;
        var shorter = (1 << k) - used.Count;
        var clen = new byte[19];
        for (var i = 0; i < used.Count; i++) clen[used[i]] = (byte)(i < shorter ? k - 1 : k);
        var hclen = 19;
        while (hclen > 4 && clen[A2CodeLengthOrder[hclen - 1]] == 0) hclen--;
        bits.Value(lit.Length - 257, 5);
        bits.Value(dist.Length - 1, 5);
        bits.Value(hclen - 4, 4);
        for (var i = 0; i < hclen; i++) bits.Value(clen[A2CodeLengthOrder[i]], 3);
        var clCodes = A2Codes(clen);
        foreach (var (symbol, extra) in runs)
        {
            bits.Code(clCodes[symbol], clen[symbol]);
            switch (symbol)
            {
                case 16:
                    bits.Value(extra, 2);
                    break;
                case 17:
                    bits.Value(extra, 3);
                    break;
                case 18:
                    bits.Value(extra, 7);
                    break;
            }
        }

        var litCodes = A2Codes(lit);
        var distCodes = A2Codes(dist);
        void Symbol(int s)
        {
            Assert.True(lit[s] > 0, $"Symbol {s} ohne Code");
            bits.Code(litCodes[s], lit[s]);
        }
        foreach (var step in steps)
        {
            if (step.Literal >= 0)
            {
                Symbol(step.Literal);
                continue;
            }
            var l = A2Index(A2LengthBase, step.Length);
            Symbol(257 + l);
            bits.Value(step.Length - A2LengthBase[l], A2LengthExtra[l]);
            var d = A2Index(A2DistanceBase, step.Distance);
            Assert.True(dist[d] > 0, $"Abstandscode {d} ohne Code");
            bits.Code(distCodes[d], dist[d]);
            bits.Value(step.Distance - A2DistanceBase[d], A2DistanceExtra[d]);
        }
        Symbol(256);
    }

    /// <summary>The code lengths the run-length symbols stand for (RFC 1951, 3.2.7: 16 repeats the previous length, 17 and 18 repeat zero).</summary>
    private static byte[] V1Expanded((int Symbol, int Extra)[] runs)
    {
        var lengths = new List<byte>();
        foreach (var (symbol, extra) in runs)
            switch (symbol)
            {
                case < 16:
                    lengths.Add((byte)symbol);
                    break;
                case 16:
                    lengths.AddRange(Enumerable.Repeat(lengths[^1], 3 + extra));
                    break;
                case 17:
                    lengths.AddRange(new byte[3 + extra]);
                    break;
                default:
                    lengths.AddRange(new byte[11 + extra]);
                    break;
            }
        return [.. lengths];
    }

    /// <summary>
    /// The one run that holds both the last code length of the literal/length alphabet and the first of the distance alphabet (RFC 1951,
    /// 3.2.7, sentence 20); it fails if no run crosses that boundary.
    /// </summary>
    /// <param name="runs">The run-length symbols with their extra bits.</param>
    /// <param name="hlit">The number of literal/length code lengths.</param>
    /// <returns>The symbol and its extra bits.</returns>
    private static (int Symbol, int Extra) V1RunAcrossTheBoundary((int Symbol, int Extra)[] runs, int hlit)
    {
        var at = 0;
        foreach (var run in runs)
        {
            var width = run.Symbol switch { < 16 => 1, 16 or 17 => 3 + run.Extra, _ => 11 + run.Extra };
            if (at < hlit && at + width > hlit) return run;
            at += width;
        }
        Assert.Fail($"kein Lauf über die Grenze bei {hlit}");
        return default;
    }
}
