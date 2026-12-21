using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Filters.Jpeg;
using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Core.Pdf.Graphics;

/// <summary>
/// What the PDF says about a JPEG beside its data (docs/FEHLERGEDAECHTNIS.md, No. 457, Analyse E-25 and E-34), put into a copy of it when the
/// JPEG becomes a file of its own (image export), so that other programs read it as the PDF means it. Decoding does not need it: the own decoder
/// (<see cref="Filters.Jpeg.JpegDecoder"/>, FG 805) reads /ColorTransform and the number of lines itself.
/// </summary>
internal static class JpegHeader
{
    private static readonly PdfName ColorTransformName = PdfName.Get("ColorTransform");

    /// <summary>
    /// The JPEG as another program should read it:
    /// <list type="bullet">
    /// <item>It begins with SOI: a file whose first marker is not SOI is an error condition (ITU-T T.81, E.2.1). Bytes before SOI, which the
    /// display passes over (S-A A14), stay out of the file.</item>
    /// <item>The number of lines: the header may hold 0 with the number in a DNL segment after the first scan, which may also redefine a
    /// number in the header (ITU-T T.81, B.2.2 and B.2.5), or a scanner wrote a placeholder there. Many programs read no DNL; with the
    /// placeholder, a progressive JPEG expects more blocks in every scan than there are and is not shown at all (a public test file
    /// bug_86459). The number the decoder takes (<see cref="JpegDecoder.LinesOf"/>) goes into the header and the DNL segment out, so that
    /// the file shows the lines the display shows (docs/FEHLERGEDAECHTNIS.md, No. 1523).</item>
    /// <item>/ColorTransform of three or four components (ISO 32000-2, 7.4.8, Table 13): an Adobe marker in the data decides, otherwise this
    /// entry. Other programs know only the marker (and take a JFIF marker for YCbCr), so the entry goes in as a marker, and a JFIF marker
    /// beside a marker or an entry that says RGB becomes another application marker.</item>
    /// <item>Four components the PDF shows complemented (/Decode [1 0 1 0 1 0 1 0]) get the Adobe marker, which says so outside PDF
    /// (ITU-T T.872, 6.5.3); with /ColorTransform 1 its transform is 2 (YCCK).</item>
    /// <item>The profile that gives the colours of the colour space goes in as APP2 segments in place of the file's own (ITU-T T.872, 6.5.2):
    /// in a PDF the colour space decides (ISO 32000-2, 8.9.5.1), outside PDF only the profile in the file. For a device colour space of grey
    /// or RGB there is none, and the file's own goes out (docs/FEHLERGEDAECHTNIS.md, No. 1538).</item>
    /// <item>An Adobe marker or a part of a profile behind the first scan says nothing: the colour transform and the profile are fixed before it
    /// (AUS-78, AUS-72), and the display does not read them there. A program that takes the last marker of the file or gathers the parts of a
    /// profile wherever they stand would; they go out (docs/FEHLERGEDAECHTNIS.md, No. 1542).</item>
    /// </list>
    /// A marker that is added stands behind the JFIF marker and its extension markers, which stand immediately after SOI (Adobe TN 5116, 20,
    /// sentence 6; JFIF 1.02, 6), otherwise right after SOI.
    /// </summary>
    /// <param name="data">The JPEG.</param>
    /// <param name="parms">The /DecodeParms of DCTDecode.</param>
    /// <param name="pdfHeight">/Height of the image; 0 if unknown.</param>
    /// <param name="complemented">Four components that the PDF shows complemented (/Decode [1 0 1 0 1 0 1 0]).</param>
    /// <param name="profile">The ICC profile of the colour space in place of the file's own; empty to leave the file without one; null to keep
    /// the file's own (data the PDF gives no meaning).</param>
    /// <returns>The same array if nothing is to change, otherwise a copy.</returns>
    public static byte[] Prepare(byte[] data, PdfDictionary? parms, long pdfHeight, bool complemented = false, byte[]? profile = null)
    {
        var start = JpegDecoder.Start(data);
        if (start < 0) return data;
        if (start > 0) data = data[start..];
        int sof = -1, afterSof = -1, components = 0, adobe = -1, jfif = -1, scan = -1, behindJfif = 2;
        var profileSegments = new List<(int At, int Length)>();
        // the segments as the decoder walks them (bytes between segments, a second SOI and the EOI of table-specification data passed over)
        for (var at = JpegDecoder.NextSegment(data, 2, false); at >= 0; at = JpegDecoder.NextSegment(data, at, sof >= 0))
        {
            var marker = data[at + 1];
            var length = data[at + 2] << 8 | data[at + 3];
            if (length < 2 || at + 2 + length > data.Length) return data;
            // SOF0 … SOF15 except DHT (C4), JPG (C8), DAC (CC)
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC) && length >= 8 && sof < 0)
            {
                sof = at;
                afterSof = at + 2 + length;
                components = data[at + 9];
            }
            else if (marker == 0xEE && length >= 14 && data.AsSpan(at + 4, 5).SequenceEqual("Adobe"u8))
            {
                adobe = at;   // as the decoder takes it: twelve bytes or more beginning „Adobe“ (S-A A121), the last before the first scan (AUS-78)
            }
            else if (marker == 0xE0 && length >= 7 && data.AsSpan(at + 4, 5).SequenceEqual("JFIF\0"u8))
            {
                jfif = at;
                if (at == 2) behindJfif = at + 2 + length;
            }
            else if (marker == 0xE0 && length >= 7 && at == behindJfif && behindJfif > 2 && data.AsSpan(at + 4, 5).SequenceEqual("JFXX\0"u8))
            {
                behindJfif = at + 2 + length;
            }
            else if (marker == 0xE2 && JpegIccProfile.IsPart(data.AsSpan(at + 4, length - 2)))
            {
                profileSegments.Add((at, 2 + length));
            }
            else if (marker == 0xDA)
            {
                scan = at + 2 + length;
                break;
            }
            at += 2 + length;
        }
        if (sof < 0 || scan < 0) return data;
        var behind = BehindTheFirstScan(data, scan);

        var result = data;
        var header = data[sof + 5] << 8 | data[sof + 6];
        var (count, dnl) = JpegDecoder.Dnl(data, afterSof);
        var lines = JpegDecoder.LinesOf(count, header, pdfHeight);
        if (lines > 0 && lines != header)
        {
            // without the DNL segment, which only repeats the number now in the header
            result = dnl < 0 ? (byte[])data.Clone() : [.. data.AsSpan(0, dnl), .. data.AsSpan(dnl + 6)];
            result[sof + 5] = (byte)(lines >> 8);
            result[sof + 6] = (byte)lines;
            // the segments behind the DNL segment moved with it
            if (dnl >= 0) behind = [.. behind.Select(b => b.At > dnl ? (b.At - 6, b.Length) : b)];
        }

        // Three components: the entry decides either way. Four: the marker says „complemented“ (ITU-T T.872, 6.5.3), with transform 2 for
        // /ColorTransform 1 (YCCK to CMYK; docs/FEHLERGEDAECHTNIS.md, No. 738, 1466). One or two components: ignored, as the norm says.
        byte[]? added = null;
        var transform = JpegOptions.Transform(parms?.GetInteger(ColorTransformName));
        if (components == 3 && adobe < 0 && transform is { } t3)
        {
            added = AdobeMarker(t3 == 0 ? 0 : 1);
            // a JFIF marker means YCbCr to common decoders, before the Adobe marker; the norm knows only the Adobe marker and the entry — as
            // another application marker it is passed over
            if (jfif >= 0 && t3 == 0)
            {
                if (ReferenceEquals(result, data)) result = (byte[])data.Clone();
                result[jfif + 1] = 0xEF;
            }
        }
        else if (components == 3 && adobe >= 0 && jfif >= 0 && data[adobe + 15] == 0)
        {
            // the Adobe marker in the data says RGB, which decides in a PDF (ISO 32000-2, 7.4.8, Table 13); outside PDF the JFIF marker says
            // YCbCr (ITU-T T.871, 6.2), so it becomes another application marker, as above
            result = ReferenceEquals(result, data) ? (byte[])data.Clone() : result;
            result[jfif + 1] = 0xEF;
        }
        else if (components == 4 && adobe < 0 && complemented)
            added = AdobeMarker(transform is { } t && t != 0 ? 2 : 0);
        var profileChunks = profile is null ? [] : JpegIccProfile.Segments(profile);
        // the file's own profile out wherever the colour space decides; what says nothing behind the first scan always
        List<(int At, int Length)> drop = [.. profile is not null ? profileSegments : [], .. behind];
        if (added is null && profileChunks.Count == 0 && drop.Count == 0) return result;

        // the added segments behind JFIF and its extensions
        using var output = new MemoryStream(result.Length + (added?.Length ?? 0) + profileChunks.Sum(c => c.Length));
        output.Write(result, 0, behindJfif);
        if (added is not null) output.Write(added);
        foreach (var chunk in profileChunks) output.Write(chunk);
        var from = behindJfif;
        foreach (var (at, length) in drop)
        {
            output.Write(result, from, at - from);
            from = at + length;
        }
        output.Write(result, from, result.Length - from);
        return output.ToArray();
    }

    /// <summary>
    /// The Adobe markers and the parts of a profile behind the first scan (its entropy-coded data begin at <paramref name="scan"/>), in the
    /// order they stand; the walk stops at EOI or at a damaged length.
    /// </summary>
    private static List<(int At, int Length)> BehindTheFirstScan(byte[] data, int scan)
    {
        var found = new List<(int At, int Length)>();
        for (var at = JpegBits.NextMarker(data, scan, data.Length); at >= 0;)
        {
            var marker = data[at + 1];
            if (marker is >= 0xD0 and <= 0xD7)
            {
                at = JpegBits.NextMarker(data, at + 2, data.Length);
                continue;
            }
            if (marker == 0xD9 || at + 4 > data.Length) break;
            var length = data[at + 2] << 8 | data[at + 3];
            if (length < 2 || at + 2 + length > data.Length) break;
            if (marker == 0xEE && length >= 14 && data.AsSpan(at + 4, 5).SequenceEqual("Adobe"u8)
                || marker == 0xE2 && JpegIccProfile.IsPart(data.AsSpan(at + 4, length - 2)))
                found.Add((at, 2 + length));
            at = JpegBits.NextMarker(data, at + 2 + length, data.Length);
        }
        return found;
    }

    /// <summary>
    /// The transform of the Adobe marker as the decoder takes it (Adobe TN 5116, 18; twelve bytes or more, S-A A121): the last one before the
    /// first scan; one behind it does not count (AUS-78; docs/FEHLERGEDAECHTNIS.md, No. 1537).
    /// </summary>
    /// <param name="data">The JPEG.</param>
    /// <returns>The transform code, or null without the marker.</returns>
    public static int? AdobeTransform(byte[] data)
    {
        var start = JpegDecoder.Start(data);
        if (start < 0) return null;
        var frame = false;
        int? transform = null;
        for (var at = JpegDecoder.NextSegment(data, start + 2, false); at >= 0; at = JpegDecoder.NextSegment(data, at, frame))
        {
            var marker = data[at + 1];
            var length = data[at + 2] << 8 | data[at + 3];
            if (marker == 0xDA || length < 2 || at + 2 + length > data.Length) break;
            frame |= JpegDecoder.IsFrame(marker);
            if (marker == 0xEE && length >= 14 && data.AsSpan(at + 4, 5).SequenceEqual("Adobe"u8)) transform = data[at + 15];
            at += 2 + length;
        }
        return transform;
    }

    /// <summary>
    /// An Adobe marker (Adobe TN 5116, 18) with version 100, no flags and the transform, in the form ITU-T T.872, 6.5.3 specifies for every reader;
    /// written without the consultation with the publisher TN 5116, 18 asks of those who write it (S-B B80).
    /// </summary>
    private static byte[] AdobeMarker(int transform) =>
        [0xFF, 0xEE, 0x00, 0x0E, (byte)'A', (byte)'d', (byte)'o', (byte)'b', (byte)'e', 0x00, 0x64, 0x00, 0x00, 0x00, 0x00, (byte)transform];
}
