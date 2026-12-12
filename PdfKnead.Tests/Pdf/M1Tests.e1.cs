using System.Text;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Rendering;
using SkiaSharp;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// Syntax (Konformitätsabgleich M1, docs/normabgleich/M1-syntax.md): the limits of the first edition of the PDF norm
/// (ISO 32000-1, Annex C) where they bind the writer and the reader of PDF-Knead.
/// </summary>
public sealed partial class M1NormTests
{
    /// <summary>
    /// ISO 32000-1, C.2, sentences 1–3: a file with a classic cross-reference table holds at most 10^10 bytes — an entry of the
    /// table names an offset in ten digits. The writers ask for every offset they put into such a table: the largest one of ten
    /// digits passes, one digit more is refused with a message instead of being shortened to another place of the file.
    /// </summary>
    [Fact]
    public void Writer_AnOffsetOfMoreThanTenDigits_IsRefusedForAClassicTable_NotShortened()
    {
        Assert.Equal(0, PdfLimits.TableOffset(0));
        Assert.Equal(9_999_999_999, PdfLimits.TableOffset(9_999_999_999));
        var refused = Assert.Throws<PdfLimitException>(() => PdfLimits.TableOffset(10_000_000_000));
        Assert.False(string.IsNullOrWhiteSpace(refused.Message));
        Assert.Throws<PdfLimitException>(() => PdfLimits.TableOffset(-1));
    }

    /// <summary>One page of 200 × 200 with the given content, rendered at 72 dpi (one pixel per unit).</summary>
    private static SKBitmap E1Rendered(string content)
    {
        var file = DocumentStructureNormTests.FileOf("<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        using var doc = PdfDocument.Open(file);
        var page = doc.Pages[0];
        return SkiaRenderer.RenderPage(PageInterpreter.Build(doc, page), doc, page, 1, new ImageCache());
    }

    /// <summary>
    /// ISO 32000-1, C.2, sentences 18 and 19 (a reader takes at least 28 levels of q) at the limit PDF-Knead sets itself: a q
    /// beyond the limit of saved states saves nothing, and its own Q restores nothing — the Q after it restores the level below
    /// the limit, whose colour the square then takes. Before, the Q of the q passed over took the state of the level below,
    /// and every Q after it restored one level too far.
    /// </summary>
    [Fact]
    public void Reader_AQBeyondTheLimitOfSavedStates_TakesItsOwnQWithIt_TheLevelsBelowRestoreTheirOwnStates()
    {
        var content = new StringBuilder("1 0 0 rg ");                                   // red below every level
        for (var i = 0; i < PdfLimits.MaxGraphicsStateDepth - 1; i++) content.Append("q ");
        content.Append("0 0 1 rg q ");                                                   // the last level that is saved holds blue
        content.Append("0 1 0 rg q Q ");                                                 // green; a q beyond the limit and its Q
        content.Append("Q 50 50 100 100 re f ");                                         // back on the last saved level: blue
        for (var i = 0; i < PdfLimits.MaxGraphicsStateDepth - 1; i++) content.Append("Q ");
        using var image = E1Rendered(content.ToString());
        var pixel = image.GetPixel(100, 100);
        Assert.True(pixel is { Blue: > 200, Red: < 60, Green: < 60 }, $"{pixel}");
    }
}
