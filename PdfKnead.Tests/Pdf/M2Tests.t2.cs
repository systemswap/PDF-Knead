using System.Text;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, what compressing writes for a stream that was text before (ISO 32000-2, 7.4.1 sentence 16; 7.4.4.2): a foreign
/// LZW content stream is packed again as Flate, and the strong Flate packer writes binary data that reads back to the same text. Helpers
/// have the prefix T2.
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// A content stream of plain ASCII text: short enough for LZW with 9-bit literal codes only (below 254 codes, before the code width
    /// grows), long enough that Flate packs it below that LZW form.
    /// </summary>
    private static readonly byte[] T2Content = Encoding.ASCII.GetBytes(
        string.Concat(Enumerable.Range(0, 5).Select(i => $"BT /F1 6 Tf 10 {190 - 7 * i} Td (Zeile {i} der Seite) Tj ET\n")));

    /// <summary>Saves the page with <paramref name="compression"/>; returns the content stream's filter, raw bytes and decoded bytes.</summary>
    private static (string? Filter, byte[] Raw, byte[] Decoded) T2Saved(byte[] file, CompressionSettings compression)
    {
        using var saved = DocumentStructureNormTests.Saved(file, new PdfSaveOptions { Compression = compression });
        var part = Assert.Single(A1ContentParts(saved));
        var decoded = saved.DecodeStream(part);
        Assert.False(decoded.Truncated);
        return (part.Dictionary.GetName(PdfName.Filter)?.Value, saved.GetRawStreamData(part), decoded.Data);
    }

    /// <summary>
    /// Compressing takes a foreign LZW content stream apart and packs it again as Flate (PDF-Knead writes no LZW, 7.4.4.2): the
    /// packed bytes are binary although the content is ASCII text (7.4.1 sentence 16), and they read back to the same content.
    /// </summary>
    [Fact]
    public void T2_Compression_ForeignLzwContent_RepackedAsBinaryFlate()
    {
        Assert.InRange(T2Content.Length, 64, 250);
        var lzw = PdfARuleCases.Lzw(T2Content);
        Assert.Equal(T2Content, StreamFilters.Decode(lzw, A1LzwFilter).Data);
        var file = A1PageWithContents($"<< /Length {lzw.Length} /Filter /LZWDecode >>\nstream\n{A1Latin1(lzw)}\nendstream");

        var (filter, raw, decoded) = T2Saved(file, CompressionSettings.For(CompressionPreset.Lossless));

        Assert.Equal("FlateDecode", filter);
        Assert.True(raw.Length < lzw.Length, $"{lzw.Length} → {raw.Length}");
        Assert.Contains(raw, b => b >= 0x80);
        Assert.Equal(T2Content, decoded);
    }

    /// <summary>
    /// "Flate – strong" packs a content stream of ASCII text with the own Deflate packer: binary bytes (7.4.1 sentence 16), not larger
    /// than the strongest level of the system packer, and they read back to the same content.
    /// </summary>
    [Fact]
    public void T2_Compression_StrongFlate_AsciiContent_PackedBinary_ReadsBack()
    {
        var file = A1PageWithContents($"<< /Length {T2Content.Length} >>\nstream\n{A1Latin1(T2Content)}\nendstream");
        var lossless = CompressionSettings.For(CompressionPreset.Lossless);

        var normal = T2Saved(file, lossless);
        var strong = T2Saved(file, lossless with { StrongFlate = true });

        Assert.Equal("FlateDecode", strong.Filter);
        Assert.True(strong.Raw.Length <= normal.Raw.Length, $"{normal.Raw.Length} → {strong.Raw.Length}");
        Assert.Contains(strong.Raw, b => b >= 0x80);
        Assert.Equal(T2Content, strong.Decoded);
        Assert.Equal(T2Content, normal.Decoded);
    }
}
