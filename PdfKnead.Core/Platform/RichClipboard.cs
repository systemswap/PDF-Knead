using System.Globalization;
using System.Text;

namespace PdfKnead.Core.Platform;

/// <summary>A piece of what is copied from the document view, in reading order.</summary>
public abstract record ClipPart;

/// <summary>Text; its lines are separated by a line feed.</summary>
/// <param name="Text">The text.</param>
public sealed record ClipText(string Text) : ClipPart;

/// <summary>An image.</summary>
/// <param name="Png">The image as a PNG file.</param>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="WidthPoints">Width on the page in points (1/72 inch).</param>
/// <param name="HeightPoints">Height on the page in points.</param>
public sealed record ClipImage(byte[] Png, int Width, int Height, double WidthPoints, double HeightPoints) : ClipPart;

/// <summary>
/// Text and images for the clipboard in the two formats word processors read: HTML with the images inside it (data URLs) and RTF
/// with the images as embedded PNG pictures. Not every program reads both — some take images only from RTF —, so a copy offers
/// both beside the plain text. Nothing here touches the clipboard itself; the window does that.
/// </summary>
public static class RichClipboard
{
    /// <summary>Name of the HTML format on the Windows clipboard („CF_HTML“).</summary>
    public const string WindowsHtmlFormat = "HTML Format";

    /// <summary>Name of the RTF format on the Windows clipboard.</summary>
    public const string WindowsRtfFormat = "Rich Text Format";

    /// <summary>Media type of HTML on clipboards that name their formats by media type (X11, Wayland).</summary>
    public const string HtmlMediaType = "text/html";

    /// <summary>Media type of RTF on such clipboards.</summary>
    public const string RtfMediaType = "text/rtf";

    /// <summary>The parts as an HTML fragment: a paragraph per text part (its lines broken by &lt;br&gt;), a paragraph per image.</summary>
    /// <param name="parts">The parts in reading order.</param>
    /// <returns>The fragment, without &lt;html&gt; or &lt;body&gt; around it.</returns>
    public static string HtmlFragment(IReadOnlyList<ClipPart> parts)
    {
        var html = new StringBuilder();
        foreach (var part in parts)
        {
            switch (part)
            {
                case ClipText { Text.Length: > 0 } text:
                    html.Append("<p>");
                    var first = true;
                    foreach (var line in text.Text.Split('\n'))
                    {
                        if (!first) html.Append("<br>");
                        first = false;
                        AppendEscaped(html, line.TrimEnd('\r'));
                    }
                    html.Append("</p>");
                    break;
                case ClipImage image:
                    // CSS pixels: 96 to the inch, the page measures in 72
                    html.Append("<p><img alt=\"\" width=\"").Append(CssPixels(image.WidthPoints, image.Width))
                        .Append("\" height=\"").Append(CssPixels(image.HeightPoints, image.Height))
                        .Append("\" src=\"data:image/png;base64,").Append(Convert.ToBase64String(image.Png)).Append("\"></p>");
                    break;
            }
        }
        return html.ToString();
    }

    private static string CssPixels(double points, int pixels) =>
        (points > 0 ? Math.Max(1, (int)Math.Round(points * 96 / 72)) : pixels).ToString(CultureInfo.InvariantCulture);

    private static void AppendEscaped(StringBuilder html, string text)
    {
        foreach (var c in text)
        {
            switch (c)
            {
                case '&': html.Append("&amp;"); break;
                case '<': html.Append("&lt;"); break;
                case '>': html.Append("&gt;"); break;
                case '"': html.Append("&quot;"); break;
                default:
                    if (c >= ' ' || c == '\t') html.Append(c);   // control characters have no place in HTML
                    break;
            }
        }
    }

    /// <summary>An HTML fragment as a whole document in UTF-8, for clipboards that name the format by its media type.</summary>
    /// <param name="fragment">The fragment (<see cref="HtmlFragment"/>).</param>
    /// <returns>The bytes.</returns>
    public static byte[] HtmlDocument(string fragment) =>
        Encoding.UTF8.GetBytes("<html><head><meta http-equiv=\"content-type\" content=\"text/html; charset=utf-8\"></head><body>" + fragment + "</body></html>");

    /// <summary>
    /// An HTML fragment in the form of the Windows clipboard: a header of byte offsets (ten digits each, counted in the UTF-8 bytes of
    /// the whole), then the document with the fragment between its two marker comments.
    /// </summary>
    /// <param name="fragment">The fragment (<see cref="HtmlFragment"/>).</param>
    /// <returns>The bytes.</returns>
    public static byte[] WindowsHtml(string fragment)
    {
        const string Header = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        const string Before = "<html><body><!--StartFragment-->";
        const string After = "<!--EndFragment--></body></html>";
        var headerLength = string.Format(CultureInfo.InvariantCulture, Header, 0, 0, 0, 0).Length;   // ASCII: characters = bytes
        var body = Encoding.UTF8.GetByteCount(fragment);
        var startFragment = headerLength + Before.Length;
        var endFragment = startFragment + body;
        var all = string.Format(CultureInfo.InvariantCulture, Header, headerLength, endFragment + After.Length, startFragment, endFragment) + Before + fragment + After;
        return Encoding.UTF8.GetBytes(all);
    }

    /// <summary>The parts as an RTF document (ASCII): text with its line breaks, images as PNG pictures in their size on the page.</summary>
    /// <param name="parts">The parts in reading order.</param>
    /// <returns>The bytes.</returns>
    public static byte[] Rtf(IReadOnlyList<ClipPart> parts)
    {
        var rtf = new StringBuilder(@"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0\fswiss Arial;}}\f0\fs22 ");
        foreach (var part in parts)
        {
            switch (part)
            {
                case ClipText { Text.Length: > 0 } text:
                    foreach (var c in text.Text)
                    {
                        switch (c)
                        {
                            case '\n': rtf.Append(@"\line "); break;
                            case '\r': break;
                            case '\t': rtf.Append(@"\tab "); break;
                            case '\\' or '{' or '}': rtf.Append('\\').Append(c); break;
                            // beyond ASCII: the UTF-16 unit as a signed number, „?“ for a reader that does not know \u
                            default:
                                if (c < ' ') break;
                                if (c < 0x80) rtf.Append(c);
                                else rtf.Append(@"\u").Append(((short)c).ToString(CultureInfo.InvariantCulture)).Append('?');
                                break;
                        }
                    }
                    rtf.Append(@"\par ");
                    break;
                case ClipImage image:
                    // the goal size in twips (1/20 point)
                    var goalWidth = (int)Math.Round((image.WidthPoints > 0 ? image.WidthPoints : image.Width * 0.75) * 20);
                    var goalHeight = (int)Math.Round((image.HeightPoints > 0 ? image.HeightPoints : image.Height * 0.75) * 20);
                    rtf.Append(@"{\pict\pngblip\picw").Append(image.Width.ToString(CultureInfo.InvariantCulture))
                        .Append(@"\pich").Append(image.Height.ToString(CultureInfo.InvariantCulture))
                        .Append(@"\picwgoal").Append(goalWidth.ToString(CultureInfo.InvariantCulture))
                        .Append(@"\pichgoal").Append(goalHeight.ToString(CultureInfo.InvariantCulture)).Append(' ')
                        .Append(Convert.ToHexString(image.Png).ToLowerInvariant()).Append(@"}\par ");
                    break;
            }
        }
        rtf.Append('}');
        return Encoding.ASCII.GetBytes(rtf.ToString());
    }
}
