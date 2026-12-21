using System.Text;

namespace PdfKnead.Core.Pdf.Editing;

/// <summary>What a piece of a MIME message is, for the one who searches it.</summary>
internal enum MimePieceKind
{
    /// <summary>The header fields of an entity as text: unfolded, encoded words and extended parameter values decoded.</summary>
    Header,

    /// <summary>The body of a textual part, decoded from its transfer encoding and its character set.</summary>
    Text,

    /// <summary>The body of any other part, decoded from its transfer encoding: a file of its own (an attached PDF, an archive).</summary>
    Data,

    /// <summary>Something that could not be taken apart or decoded: what it holds is unknown.</summary>
    Undecodable,
}

/// <summary>A piece of a MIME message.</summary>
/// <param name="Kind">What the piece is.</param>
/// <param name="Type">The media type of its part, type and subtype in lower case; empty for headers and undecodable pieces.</param>
/// <param name="Text">The text of a header or a textual body; otherwise null.</param>
/// <param name="Data">The decoded bytes of a body; null for headers and undecodable pieces.</param>
internal readonly record struct MimePiece(MimePieceKind Kind, string Type, string? Text, byte[]? Data);

/// <summary>
/// Takes a MIME message apart for searching it — an e-mail kept as an attachment, or any other entity with MIME header fields: the parts
/// of multipart content between their boundary lines (RFC 2046, 5.1.1), each decoded from its own transfer encoding (5.1, base64 and
/// quoted-printable), an encapsulated message as an entity of its own (5.2.1), header fields with their encoded words. As raw text such a
/// message hides what an encoded part or header says, and a search would call it clean (docs/FEHLERGEDAECHTNIS.md, No. 1387). Nothing
/// is composed, displayed or fetched; what cannot be decoded is said so. Base64 and quoted-printable only shrink and the parts of a
/// multipart body do not overlap, so the pieces together are never larger than the message; nesting and the number of parts are limited.
/// </summary>
internal static class MimeMessage
{
    /// <summary>The deepest nesting of multipart bodies and encapsulated messages that is followed.</summary>
    internal const int MaxNesting = 20;

    /// <summary>The most parts of one message that are taken apart.</summary>
    internal const int MaxParts = 2000;

    private const string DefaultType = "text/plain";

    static MimeMessage() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);   // character sets named by parts and headers

    /// <summary>The pieces of a message.</summary>
    /// <param name="data">The bytes of the message.</param>
    /// <returns>
    /// Its pieces in their order, or null if the data does not begin like an entity with MIME header fields (MIME-Version, Content-Type
    /// or Content-Transfer-Encoding among its header fields).
    /// </returns>
    public static List<MimePiece>? Read(byte[] data)
    {
        if (!Header.TryParse(data, 0, data.Length, out var header) || !header.IsMime) return null;
        var pieces = new List<MimePiece>();
        var parts = MaxParts;
        Entity(data, header, data.Length, DefaultType, 0, pieces, ref parts);
        return pieces;
    }

    /// <summary>
    /// Whether a text names a transfer encoding other than the identity ones on a line of its own, as the header field of an entity does:
    /// then it holds encoded content — a message quoted in a text, several messages in one file — that a search of the text does not see.
    /// </summary>
    /// <param name="text">The text.</param>
    public static bool NamesAnEncoding(string text)
    {
        const string Field = "content-transfer-encoding:";
        for (var at = text.IndexOf(Field, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(Field, at + Field.Length, StringComparison.OrdinalIgnoreCase))
        {
            var before = at - 1;
            while (before >= 0 && text[before] is ' ' or '\t' or '>') before--;   // indented or quoted
            if (before >= 0 && text[before] is not ('\n' or '\r')) continue;
            var end = text.IndexOfAny(['\r', '\n'], at);
            var value = (end < 0 ? text[(at + Field.Length)..] : text[(at + Field.Length)..end]).Trim();
            if (!IsIdentity(value)) return true;
        }
        return false;
    }

    private static bool IsIdentity(string encoding) =>
        encoding.Length == 0 || encoding.Equals("7bit", StringComparison.OrdinalIgnoreCase) || encoding.Equals("8bit", StringComparison.OrdinalIgnoreCase)
        || encoding.Equals("binary", StringComparison.OrdinalIgnoreCase);

    /// <summary>One entity: its header as text, then its body by its transfer encoding and its media type.</summary>
    /// <param name="data">The bytes the entity lies in.</param>
    /// <param name="header">Its parsed header; the body begins where the header ends.</param>
    /// <param name="end">The end of the body in <paramref name="data"/>.</param>
    /// <param name="defaultType">The media type of an entity without Content-Type (RFC 2046, 5.1.5: message/rfc822 in a digest).</param>
    /// <param name="nesting">How many multipart bodies and messages enclose the entity.</param>
    /// <param name="pieces">Receives the pieces.</param>
    /// <param name="parts">The parts that may still be taken apart.</param>
    private static void Entity(byte[] data, Header header, int end, string defaultType, int nesting, List<MimePiece> pieces, ref int parts)
    {
        var decoded = true;
        var text = header.Text(ref decoded);
        if (text.Length > 0) pieces.Add(new MimePiece(MimePieceKind.Header, "", text, null));
        var contentType = header.Get("content-type");
        var type = contentType is null ? defaultType : MediaType.TypeAndSubtype(contentType) ?? DefaultType;
        var parameters = contentType is null ? [] : Parameters(contentType, ref decoded);
        if (!decoded) pieces.Add(Undecodable);
        decoded = true;
        var start = header.BodyStart;
        // A transfer encoding is taken off whatever the entity is — also off multipart content and an encapsulated message, where a
        // composer must not use one (RFC 2046, 5.1 and 5.2.1): a search that finds more is the safer one (S-A A298).
        var encoding = header.Get("content-transfer-encoding") ?? "";
        if (encoding.Equals("base64", StringComparison.OrdinalIgnoreCase)) (data, start, end) = Whole(Base64(data.AsSpan(start, end - start)));
        else if (encoding.Equals("quoted-printable", StringComparison.OrdinalIgnoreCase)) (data, start, end) = Whole(QuotedPrintable(data.AsSpan(start, end - start)));
        else if (!IsIdentity(encoding))
        {
            pieces.Add(Undecodable);   // a private or unknown encoding (RFC 2046, 5.1: only these are defined)
            return;
        }

        if (type.StartsWith("multipart/", StringComparison.Ordinal))
        {
            // RFC 2046, 5.1.1: white space at the end of a boundary was added in transport
            if (nesting >= MaxNesting || !parameters.TryGetValue("boundary", out var boundary) || (boundary = boundary.TrimEnd()).Length == 0
                || Split(data, start, end, boundary, out var preambleEnd, out var epilogueStart) is not { Count: > 0 } ranges)
            {
                pieces.Add(Undecodable);
                return;
            }
            // RFC 2046, 5.1.1: preamble and epilogue are no parts and a reader does not show them — the file holds them all the same
            if (preambleEnd > start) pieces.Add(TextPiece(DefaultType, data, start, preambleEnd, null, ref decoded));
            // RFC 2046, 5.1.5: in a digest a part without Content-Type is a message
            var partType = type == "multipart/digest" ? "message/rfc822" : DefaultType;
            foreach (var (from, to) in ranges)
            {
                if (--parts < 0 || !Header.TryParse(data, from, to, out var part))
                {
                    pieces.Add(Undecodable);
                    if (parts < 0) return;
                    continue;
                }
                Entity(data, part, to, partType, nesting + 1, pieces, ref parts);
            }
            if (epilogueStart < end) pieces.Add(TextPiece(DefaultType, data, epilogueStart, end, null, ref decoded));
            return;
        }
        switch (type)
        {
            // RFC 2046, 5.2.1: the body is a message, an entity with header fields of its own — any header field makes it one, the
            // fields a message must have are not asked for (S-A A301)
            case "message/rfc822" or "message/global" or "message/news":
                if (nesting >= MaxNesting) pieces.Add(Undecodable);
                else if (Header.TryParse(data, start, end, out var inner) && inner.Count > 0) Entity(data, inner, end, DefaultType, nesting + 1, pieces, ref parts);
                else pieces.Add(TextPiece(type, data, start, end, null, ref decoded));
                break;
            // RFC 2046, 5.2.2: a fragment of an entity whose other fragments lie elsewhere — what it encodes cannot be put together
            case "message/partial":
                pieces.Add(Undecodable);
                break;
            // RFC 2046, 5.2.3: the body only describes content that lies elsewhere; its header fields are text, nothing is fetched
            case "message/external-body":
                if (Header.TryParse(data, start, end, out var phantom))
                {
                    if (phantom.Text(ref decoded) is { Length: > 0 } described) pieces.Add(new MimePiece(MimePieceKind.Header, "", described, null));
                    // what follows those header fields is not the content (it lies elsewhere) but stands in the file all the same
                    if (phantom.BodyStart < end) pieces.Add(TextPiece(DefaultType, data, phantom.BodyStart, end, null, ref decoded));
                }
                else pieces.Add(TextPiece(DefaultType, data, start, end, null, ref decoded));
                break;
            default:
                if (type.StartsWith("text/", StringComparison.Ordinal))
                    pieces.Add(TextPiece(type, data, start, end, parameters.GetValueOrDefault("charset"), ref decoded));
                else pieces.Add(new MimePiece(MimePieceKind.Data, type, null, data.AsSpan(start, end - start).ToArray()));
                break;
        }
        if (!decoded) pieces.Add(Undecodable);
    }

    private static readonly MimePiece Undecodable = new(MimePieceKind.Undecodable, "", null, null);

    private static (byte[] Data, int Start, int End) Whole(byte[] data) => (data, 0, data.Length);

    /// <summary>A textual body in its character set; an unknown one is read byte for byte and reported.</summary>
    private static MimePiece TextPiece(string type, byte[] data, int start, int end, string? charset, ref bool decoded)
    {
        var bytes = data.AsSpan(start, end - start);
        return new MimePiece(MimePieceKind.Text, type, Decode(bytes, charset, ref decoded), bytes.ToArray());
    }

    /// <summary>
    /// Bytes as text in a named character set. Without a name, as US-ASCII or UTF-8 the text is read as UTF-8 where it is valid and byte
    /// for byte otherwise (a sender that does not say what its 8-bit text is — header fields and text without a character set are
    /// US-ASCII by the rule, bytes above 127 are read all the same, S-A A300); a name this system does not know reads byte for byte too
    /// and sets <paramref name="decoded"/> to false.
    /// </summary>
    private static string Decode(ReadOnlySpan<byte> bytes, string? charset, ref bool decoded)
    {
        charset = charset?.Trim();
        if (string.IsNullOrEmpty(charset) || charset.Equals("us-ascii", StringComparison.OrdinalIgnoreCase) || charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return Strict.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.Latin1.GetString(bytes);
            }
        }
        try
        {
            return Encoding.GetEncoding(charset).GetString(bytes);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            decoded = false;
            return Encoding.Latin1.GetString(bytes);
        }
    }

    private static readonly UTF8Encoding Strict = new(false, true);

    /// <summary>
    /// The parts of a multipart body (RFC 2046, 5.1.1): what lies between the lines that begin with two hyphens and the boundary — the
    /// boundary is compared with the beginning of a line, the whole line need not match, and the line break before such a line belongs
    /// to it, not to the part —, up to the line where two more hyphens follow the boundary; preamble and epilogue are no parts. Without
    /// the closing line the last part runs to the end (5.1.2). The boundary is taken as the parameter gives it: neither its length nor
    /// its characters are checked (S-A A299).
    /// </summary>
    /// <param name="data">The bytes the body lies in.</param>
    /// <param name="start">The beginning of the body.</param>
    /// <param name="end">The end of the body.</param>
    /// <param name="boundary">The boundary of the multipart content.</param>
    /// <param name="preambleEnd">Receives where the first boundary line begins: what lies before it is the preamble.</param>
    /// <param name="epilogueStart">Receives where the line behind the closing line begins: the epilogue, or the end without one.</param>
    /// <returns>The ranges of the parts, or null if the body has no boundary line.</returns>
    private static List<(int From, int To)>? Split(byte[] data, int start, int end, string boundary, out int preambleEnd, out int epilogueStart)
    {
        var delimiter = Encoding.Latin1.GetBytes("--" + boundary);
        List<(int, int)>? ranges = null;
        var partStart = -1;
        preambleEnd = start;
        epilogueStart = end;
        for (var pos = start; pos < end;)
        {
            var (lineEnd, next) = Line(data, pos, end);
            var line = data.AsSpan(pos, lineEnd - pos);
            if (line.StartsWith(delimiter))
            {
                if (ranges is null) preambleEnd = pos;
                ranges ??= [];
                if (partStart >= 0)
                {
                    var partEnd = pos;   // without the line break before the boundary line
                    if (partEnd > partStart && data[partEnd - 1] == '\n') partEnd--;
                    if (partEnd > partStart && data[partEnd - 1] == '\r') partEnd--;
                    ranges.Add((partStart, partEnd));
                }
                var closing = line[delimiter.Length..].StartsWith("--"u8);
                partStart = closing ? -1 : next;
                if (closing)
                {
                    epilogueStart = next;
                    break;
                }
            }
            pos = next;
        }
        if (partStart >= 0 && partStart <= end) ranges!.Add((partStart, end));
        return ranges;
    }

    /// <summary>
    /// The line beginning at a position: where its content ends (before CR LF or LF) and where the next line begins. A line feed alone
    /// ends a line like CR LF — a message that passed through a system with other line ends is still taken apart (S-A A302).
    /// </summary>
    private static (int LineEnd, int Next) Line(byte[] data, int pos, int end)
    {
        var lf = data.AsSpan(pos, end - pos).IndexOf((byte)'\n');
        if (lf < 0) return (end, end);
        var lineEnd = pos + lf;
        return (lineEnd > pos && data[lineEnd - 1] == '\r' ? lineEnd - 1 : lineEnd, pos + lf + 1);
    }

    /// <summary>Base64 (RFC 2045, 6.8) decoded; characters outside its alphabet are skipped, padding ends a group.</summary>
    private static byte[] Base64(ReadOnlySpan<byte> text)
    {
        var output = new byte[text.Length / 4 * 3 + 3];
        int n = 0, bits = 0, count = 0;
        foreach (var b in text)
        {
            int value = b switch
            {
                >= (byte)'A' and <= (byte)'Z' => b - 'A',
                >= (byte)'a' and <= (byte)'z' => b - 'a' + 26,
                >= (byte)'0' and <= (byte)'9' => b - '0' + 52,
                (byte)'+' => 62,
                (byte)'/' => 63,
                (byte)'=' => -2,
                _ => -1,
            };
            if (value == -1) continue;
            if (value == -2)
            {
                // the end of a group: two characters give one byte, three give two
                if (count >= 2) output[n++] = (byte)(bits >> (count == 2 ? 4 : 10));
                if (count == 3) output[n++] = (byte)(bits >> 2);
                bits = count = 0;
                continue;
            }
            bits = bits << 6 | value;
            if (++count < 4) continue;
            output[n++] = (byte)(bits >> 16);
            output[n++] = (byte)(bits >> 8);
            output[n++] = (byte)bits;
            bits = count = 0;
        }
        if (count >= 2) output[n++] = (byte)(bits >> (count == 2 ? 4 : 10));
        if (count == 3) output[n++] = (byte)(bits >> 2);
        return output.AsSpan(0, n).ToArray();
    }

    /// <summary>
    /// Quoted-printable (RFC 2045, 6.7) decoded: „=“ and two hexadecimal digits are a byte, „=“ at the end of a line joins it with the
    /// next, white space at the end of a line was added in transport; a „=“ followed by anything else stays as it is.
    /// </summary>
    private static byte[] QuotedPrintable(ReadOnlySpan<byte> text)
    {
        var output = new byte[text.Length];
        var n = 0;
        for (var pos = 0; pos < text.Length;)
        {
            var lf = text[pos..].IndexOf((byte)'\n');
            var next = lf < 0 ? text.Length : pos + lf + 1;
            var line = text[pos..(lf < 0 ? text.Length : pos + lf)].TrimEnd((ReadOnlySpan<byte>)" \t\r"u8);
            var soft = line.Length > 0 && line[^1] == '=';
            if (soft) line = line[..^1];
            for (var i = 0; i < line.Length; i++)
            {
                if (line[i] == '=' && i + 2 < line.Length && Hex(line[i + 1]) is >= 0 and var high && Hex(line[i + 2]) is >= 0 and var low)
                {
                    output[n++] = (byte)(high << 4 | low);
                    i += 2;
                }
                else output[n++] = line[i];
            }
            if (!soft && lf >= 0)
            {
                if (lf > 0 && text[pos + lf - 1] == '\r') output[n++] = (byte)'\r';
                output[n++] = (byte)'\n';
            }
            pos = next;
        }
        return output.AsSpan(0, n).ToArray();
    }

    /// <summary>A character as a byte; one outside of a byte is no digit of any kind.</summary>
    private static byte Low(char c) => c <= 0xFF ? (byte)c : (byte)0;

    private static int Hex(byte b) => b switch
    {
        >= (byte)'0' and <= (byte)'9' => b - '0',
        >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
        >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
        _ => -1,
    };

    /// <summary>
    /// The parameters behind the first „;“ of a header value, names in lower case: name=token or name="quoted" (RFC 2045, 5.1). A value
    /// in the extended form — name*=charset'language'percent-encoded, or split as name*0, name*1 — is decoded and joined under its name.
    /// </summary>
    /// <param name="value">The value of the header field.</param>
    /// <param name="decoded">Set to false if a value names a character set this system does not know.</param>
    private static Dictionary<string, string> Parameters(string value, ref bool decoded)
    {
        var plain = new Dictionary<string, string>(StringComparer.Ordinal);
        SortedDictionary<(string Name, int Index), (string Value, bool Extended)>? sections = null;
        var pos = value.IndexOf(';');
        while (pos >= 0 && pos < value.Length)
        {
            pos++;
            while (pos < value.Length && value[pos] is ' ' or '\t' or ';') pos++;
            var equals = value.IndexOf('=', pos);
            if (equals < 0) break;
            var name = value[pos..equals].Trim().ToLowerInvariant();
            pos = equals + 1;
            string text;
            if (pos < value.Length && value[pos] == '"')
            {
                var quoted = new StringBuilder();
                for (pos++; pos < value.Length && value[pos] != '"'; pos++)
                {
                    if (value[pos] == '\\' && pos + 1 < value.Length) pos++;
                    quoted.Append(value[pos]);
                }
                text = quoted.ToString();
                pos = value.IndexOf(';', Math.Min(pos + 1, value.Length));
            }
            else
            {
                var semicolon = value.IndexOf(';', pos);
                text = (semicolon < 0 ? value[pos..] : value[pos..semicolon]).Trim();
                pos = semicolon;
            }
            var star = name.IndexOf('*');
            if (star < 0)
            {
                plain.TryAdd(name, text);
                continue;
            }
            // name*  ·  name*0  ·  name*0*: an index, and a trailing star for the extended form
            var extended = name.EndsWith('*');
            var index = name[(star + 1)..].TrimEnd('*');
            (sections ??= []).TryAdd((name[..star], index.Length == 0 ? 0 : int.TryParse(index, out var i) ? i : int.MaxValue), (text, extended));
        }
        if (sections is null) return plain;

        string? current = null, charset = null;
        var bytes = new List<byte>();
        foreach (var ((name, _), (text, extended)) in sections)
        {
            if (name != current) Flush(ref decoded);
            current = name;
            var encoded = text;
            if (extended && bytes.Count == 0 && charset is null && text.Split('\'') is { Length: >= 3 } head)
            {
                charset = head[0];
                encoded = text[(head[0].Length + head[1].Length + 2)..];
            }
            for (var i = 0; i < encoded.Length;)
            {
                if (extended && encoded[i] == '%' && i + 2 < encoded.Length && Hex(Low(encoded[i + 1])) is >= 0 and var high && Hex(Low(encoded[i + 2])) is >= 0 and var low)
                {
                    bytes.Add((byte)(high << 4 | low));
                    i += 3;
                    continue;
                }
                var run = i + 1;
                while (run < encoded.Length && !(extended && encoded[run] == '%')) run++;
                bytes.AddRange(Encoding.UTF8.GetBytes(encoded[i..run]));
                i = run;
            }
        }
        Flush(ref decoded);
        return plain;

        void Flush(ref bool decoded)
        {
            if (current is not null) plain[current] = Decode(bytes.ToArray(), charset, ref decoded);
            bytes.Clear();
            charset = null;
        }
    }

    /// <summary>
    /// The text of a header value with its encoded words decoded: „=?charset?B?…?=“ is base64, „=?charset?Q?…?=“ quoted-printable with
    /// „_“ for a space; white space between two encoded words does not count, and neighbours in one character set are decoded together.
    /// </summary>
    /// <param name="value">The unfolded value.</param>
    /// <param name="decoded">Set to false if a word names a character set this system does not know.</param>
    private static string Words(string value, ref bool decoded)
    {
        if (!value.Contains("=?", StringComparison.Ordinal)) return value;
        var text = new StringBuilder(value.Length);
        var bytes = new List<byte>();
        string? charset = null;
        var open = (From: int.MaxValue, To: int.MaxValue);
        var pos = 0;
        while (pos < value.Length)
        {
            if (Word(value, pos, ref open) is { } word)
            {
                if (charset is not null && !charset.Equals(word.Charset, StringComparison.OrdinalIgnoreCase)) Flush(ref decoded);
                charset = word.Charset;
                if (word.Base64) bytes.AddRange(Base64(Encoding.Latin1.GetBytes(word.Content)));
                else
                    for (var i = 0; i < word.Content.Length; i++)
                    {
                        var c = word.Content[i];
                        if (c == '=' && i + 2 < word.Content.Length && Hex(Low(word.Content[i + 1])) is >= 0 and var high
                            && Hex(Low(word.Content[i + 2])) is >= 0 and var low)
                        {
                            bytes.Add((byte)(high << 4 | low));
                            i += 2;
                        }
                        else bytes.Add(c == '_' ? (byte)' ' : Low(c));
                    }
                pos += word.Length;
                // white space up to a following encoded word belongs to neither
                var gap = pos;
                while (gap < value.Length && char.IsWhiteSpace(value[gap])) gap++;
                if (gap > pos && Word(value, gap, ref open) is not null) pos = gap;
                continue;
            }
            Flush(ref decoded);
            text.Append(value[pos++]);
        }
        Flush(ref decoded);
        return text.ToString();

        void Flush(ref bool decoded)
        {
            if (charset is not null) text.Append(Decode(bytes.ToArray(), charset, ref decoded));
            bytes.Clear();
            charset = null;
        }
    }

    /// <summary>
    /// An encoded word at a position: its character set (without a language behind „*“), its content, whether it is base64, its length.
    /// The content runs up to „?=“ and holds no white space.
    /// </summary>
    /// <param name="value">The header value.</param>
    /// <param name="pos">The position.</param>
    /// <param name="open">
    /// A stretch of the value that holds neither „?=“ nor white space and ends at white space or at the end of the value — no word whose
    /// content begins in it ends. Kept between the calls for one value, so a value of many beginnings without an end is not read up to
    /// that white space or end for each of them: before, only a stretch up to the end of the value was kept, and beginnings followed by a
    /// space and a word were each read up to the space (docs/FEHLERGEDAECHTNIS.md, No. 1402).
    /// </param>
    private static (string Charset, string Content, bool Base64, int Length)? Word(string value, int pos, ref (int From, int To) open)
    {
        if (pos + 1 >= value.Length || value[pos] != '=' || value[pos + 1] != '?') return null;
        var first = value.IndexOf('?', pos + 2);
        if (first < 0 || first + 2 >= value.Length || value[first + 2] != '?') return null;
        var kind = char.ToUpperInvariant(value[first + 1]);
        if (kind is not ('B' or 'Q')) return null;
        var charset = value[(pos + 2)..first];
        if (charset.Length == 0 || charset.Any(char.IsWhiteSpace)) return null;
        var end = first + 3;
        if (end >= open.From && end < open.To) return null;
        while (end + 1 < value.Length && !(value[end] == '?' && value[end + 1] == '=') && !char.IsWhiteSpace(value[end])) end++;
        if (end + 1 >= value.Length)
        {
            open = (first + 3, int.MaxValue);
            return null;
        }
        if (char.IsWhiteSpace(value[end]))
        {
            open = (first + 3, end);
            return null;
        }
        var language = charset.IndexOf('*');
        return (language < 0 ? charset : charset[..language], value[(first + 3)..end], kind == 'B', end + 2 - pos);
    }

    /// <summary>The header fields of an entity.</summary>
    private sealed class Header
    {
        private readonly List<(string Name, string Value)> _fields = [];

        /// <summary>Where the body begins: behind the empty line that ends the header.</summary>
        public int BodyStart { get; private set; }

        /// <summary>The number of header fields.</summary>
        public int Count => _fields.Count;

        /// <summary>Whether a field says that the entity is MIME content.</summary>
        public bool IsMime => _fields.Any(f => f.Name is "mime-version" or "content-type" or "content-transfer-encoding");

        /// <summary>The value of the first field of a name (in lower case), or null.</summary>
        public string? Get(string name)
        {
            foreach (var (field, value) in _fields)
                if (field == name) return value;
            return null;
        }

        /// <summary>The fields as text, a line each, encoded words and extended parameter values decoded.</summary>
        /// <param name="decoded">Set to false if something names a character set this system does not know.</param>
        public string Text(ref bool decoded)
        {
            var text = new StringBuilder();
            foreach (var (name, value) in _fields)
            {
                text.Append(name).Append(": ").Append(Words(value, ref decoded)).Append('\n');
                if (!value.Contains("*", StringComparison.Ordinal)) continue;
                foreach (var (parameter, content) in Parameters(value, ref decoded)) text.Append(parameter).Append('=').Append(content).Append('\n');
            }
            return text.ToString();
        }

        /// <summary>
        /// Reads header fields from a position up to the first empty line: „name: value“, a line beginning with white space continues
        /// the field before it. A range that begins with the empty line has no fields (a part of a multipart body may have none).
        /// </summary>
        /// <returns>Whether every line up to the empty one is a header field or its continuation.</returns>
        public static bool TryParse(byte[] data, int start, int end, out Header header)
        {
            header = new Header();
            string? name = null;
            var value = new StringBuilder();   // a field of many continuation lines is joined once
            var pos = start;
            while (true)
            {
                var (lineEnd, next) = pos >= end ? (end, end) : Line(data, pos, end);
                if (pos >= end || lineEnd == pos)
                {
                    if (name is not null) header._fields.Add((name, value.ToString()));
                    header.BodyStart = next;
                    return true;
                }
                var decoded = true;
                if (data[pos] is (byte)' ' or (byte)'\t')
                {
                    if (name is null) return false;
                    value.Append(' ').Append(Decode(data.AsSpan(pos, lineEnd - pos), null, ref decoded).Trim());
                }
                else
                {
                    var colon = data.AsSpan(pos, lineEnd - pos).IndexOf((byte)':');
                    if (colon <= 0) return false;
                    for (var i = pos; i < pos + colon; i++)
                        if (data[i] is <= 32 or >= 127) return false;
                    if (name is not null) header._fields.Add((name, value.ToString()));
                    name = Encoding.ASCII.GetString(data, pos, colon).ToLowerInvariant();
                    value.Clear().Append(Decode(data.AsSpan(pos + colon + 1, lineEnd - pos - colon - 1), null, ref decoded).Trim());
                }
                pos = next;
            }
        }
    }
}
