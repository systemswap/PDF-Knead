using System.Text;
using PdfKnead.Core.Platform;

namespace PdfKnead.Tests.Platform;

/// <summary>The formats a selection with images offers to the clipboard beside plain text: HTML and RTF.</summary>
public sealed class RichClipboardTests
{
    private static readonly ClipPart[] Parts =
    [
        new ClipText("Preis < 5 € & \"mehr\"\nzweite Zeile {x}\\"),
        new ClipImage([0x89, 0x50, 0x4E, 0x47, 0x01, 0xFF], 120, 60, 150, 75),
        new ClipText(""),
    ];

    [Fact]
    public void HtmlFragment_EscapesText_BreaksLines_AndCarriesTheImageInside()
    {
        var html = RichClipboard.HtmlFragment(Parts);
        Assert.Equal("<p>Preis &lt; 5 € &amp; &quot;mehr&quot;<br>zweite Zeile {x}\\</p>"
            + "<p><img alt=\"\" width=\"200\" height=\"100\" src=\"data:image/png;base64,iVBORwH/\"></p>", html);
    }

    [Fact]
    public void WindowsHtml_OffsetsCountBytes_AndFrameTheFragment()
    {
        var fragment = RichClipboard.HtmlFragment(Parts);
        var bytes = RichClipboard.WindowsHtml(fragment);
        var all = Encoding.UTF8.GetString(bytes);
        int Field(string name) => int.Parse(all.Substring(all.IndexOf(name + ":", StringComparison.Ordinal) + name.Length + 1, 10));
        var start = Field("StartFragment");
        var end = Field("EndFragment");
        // the offsets are byte offsets: „€“ takes three bytes, so they differ from the positions in the string
        Assert.Equal(fragment, Encoding.UTF8.GetString(bytes, start, end - start));
        Assert.Equal("<html>", Encoding.UTF8.GetString(bytes, Field("StartHTML"), 6));
        Assert.Equal(bytes.Length, Field("EndHTML"));
        Assert.StartsWith("Version:0.9\r\nStartHTML:", all);
        Assert.Equal("<!--StartFragment-->", Encoding.UTF8.GetString(bytes, start - 20, 20));
        Assert.Equal("<!--EndFragment-->", Encoding.UTF8.GetString(bytes, end, 18));
    }

    [Fact]
    public void HtmlDocument_IsUtf8_WithItsCharsetNamed()
    {
        var text = Encoding.UTF8.GetString(RichClipboard.HtmlDocument("<p>ä€</p>"));
        Assert.Contains("charset=utf-8", text);
        Assert.Contains("<body><p>ä€</p></body>", text);
    }

    [Fact]
    public void Rtf_IsAscii_EscapesBracesAndUnicode_AndEmbedsThePng()
    {
        var bytes = RichClipboard.Rtf(Parts);
        Assert.All(bytes, b => Assert.InRange(b, (byte)0x20, (byte)0x7E));
        var rtf = Encoding.ASCII.GetString(bytes);
        Assert.StartsWith(@"{\rtf1\ansi", rtf);
        Assert.EndsWith("}", rtf);
        Assert.Contains(@"Preis < 5 \u8364? & ""mehr""\line zweite Zeile \{x\}\\\par ", rtf);
        // 150 × 75 points = 3000 × 1500 twips
        Assert.Contains(@"{\pict\pngblip\picw120\pich60\picwgoal3000\pichgoal1500 89504e4701ff}\par ", rtf);
        // braces balanced: a reader stops at the first one too many
        var plain = rtf.Replace(@"\\", "").Replace(@"\{", "").Replace(@"\}", "");
        Assert.Equal(plain.Count(c => c == '{'), plain.Count(c => c == '}'));
    }

    [Fact]
    public void Rtf_WritesCharactersBeyondTheBasicPlaneAsTwoUnits()
    {
        var rtf = Encoding.ASCII.GetString(RichClipboard.Rtf([new ClipText("😀")]));
        Assert.Contains(@"\u-10179?\u-8704?", rtf);
    }
}
