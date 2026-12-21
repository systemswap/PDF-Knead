using System.IO.Compression;
using System.Text;
using PdfKnead.Core.Pdf.Editing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// Module M3, RFC 2046, 5.1 and 5.2: an attachment that is a MIME message — an e-mail kept in a portfolio — is taken apart for the question
/// before redacting, so that words in an encoded part or header field are found (docs/FEHLERGEDAECHTNIS.md, No. 1387). The messages are
/// invented.
/// </summary>
public sealed partial class M3NormTests
{
    private const string MimeName = "Erika Mustermann";

    private static bool MimeHas(string? text) => text?.Contains(MimeName, StringComparison.OrdinalIgnoreCase) == true;

    private static AttachmentSearch MimeSearch(params string[] lines) => AttachmentText.Search(Encoding.Latin1.GetBytes(string.Join("\r\n", lines)), MimeHas);

    private static string MimeBase64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text), Base64FormattingOptions.InsertLineBreaks);

    /// <summary>
    /// RFC 2046, 5.1, sentences 27 and 28 with RFC 2045, 6.7: a part in quoted-printable is decoded — a soft line break in the middle of the
    /// name joins its halves, „=E9“ is a byte of the character set the part names. As raw text neither is found.
    /// </summary>
    [Fact]
    public void Mime_QuotedPrintablePart_SoftLineBreakAndCharacterSet_Found()
    {
        static bool Has(string? text) => text?.Contains("René Mustermann", StringComparison.Ordinal) == true;
        var message = string.Join("\r\n",
            "MIME-Version: 1.0", "Content-Type: multipart/mixed; boundary=xyz", "",
            "--xyz", "Content-Type: text/plain; charset=iso-8859-1", "Content-Transfer-Encoding: quoted-printable", "",
            "Die Abrechnung geht an Ren=E9 Muster=   ", "mann, wie besprochen.", "--xyz--", "");
        Assert.False(Has(message));
        Assert.Equal(AttachmentSearch.Hit, AttachmentText.Search(Encoding.ASCII.GetBytes(message), Has));
    }

    /// <summary>
    /// RFC 2046, 5.1.1, sentences 33 and 34 and 5.1.2: the boundary is compared with the beginning of each line, the whole line need not
    /// match — a boundary line with white space or anything else behind the boundary still parts the body; a body without its closing
    /// line (cut off in transport) is taken apart as far as it goes.
    /// </summary>
    [Theory]
    [InlineData("--xyz \t")]
    [InlineData("--xyz (Teil 2)")]
    public void Mime_BoundaryLine_ComparedWithTheBeginningOfTheLine_ACutOffBodyIsTakenApart(string line)
    {
        Assert.Equal(AttachmentSearch.Hit, MimeSearch("MIME-Version: 1.0", "Content-Type: multipart/mixed; boundary=\"xyz\"", "",
            "--xyz", "", "Erster Teil.", line, "Content-Transfer-Encoding: base64", "", MimeBase64("Fuer " + MimeName + ".\r\n")));
    }

    /// <summary>
    /// Header fields: a name in encoded words — base64 and the Q form, split over two words whose gap does not count, folded over two
    /// lines — and a file name in the extended form of a parameter are decoded and found.
    /// </summary>
    [Theory]
    [InlineData("Subject: =?utf-8?B?RXJpa2EgTXVzdGVybWFubg==?=")]
    [InlineData("Subject: Abrechnung =?iso-8859-1?Q?Erika_?=\r\n =?iso-8859-1?Q?Mustermann?= (Entwurf)")]
    [InlineData("Subject: Abrechnung Erika\r\n Mustermann")]
    [InlineData("Content-Disposition: attachment; filename*=utf-8''Erika%20Mustermann.txt")]
    [InlineData("Content-Disposition: attachment; filename*0*=utf-8''Erika%20Mus; filename*1=\"termann.txt\"")]
    public void Mime_HeaderFields_EncodedWordsAndExtendedParameters_Found(string field)
    {
        Assert.Equal(AttachmentSearch.Hit, MimeSearch("MIME-Version: 1.0", field, "Content-Type: text/plain", "", "Siehe Anhang.", ""));
    }

    /// <summary>
    /// RFC 2046, 5.1.1, sentences 56 to 59 and 5.2.1: multipart content inside multipart content, an encapsulated message inside that, and
    /// an attached PDF in base64 whose properties name the person — each level is taken apart, the PDF is searched as a file of its own.
    /// A part of a digest without a type of its own is a message (5.1.5).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Mime_NestedPartsAndAnAttachedPdf_SearchedAsFilesOfTheirOwn(bool digest)
    {
        var pdf = Convert.ToBase64String(TestPdf.Simple(1, "Vertrag " + MimeName).Build(), Base64FormattingOptions.InsertLineBreaks);
        var inner = string.Join("\r\n",
            "Subject: Weitergeleitet", "MIME-Version: 1.0", "Content-Type: multipart/mixed; boundary=\"innen 1\"", "",
            "--innen 1", "Content-Type: text/plain", "", "Vertrag anbei.",
            "--innen 1  ", "Content-Type: application/pdf; name=vertrag.pdf", "Content-Transfer-Encoding: base64", "", pdf,
            "--innen 1--", "");
        var found = digest
            ? MimeSearch("MIME-Version: 1.0", "Content-Type: multipart/digest; boundary=aussen", "", "--aussen", "", inner, "--aussen--", "")
            : MimeSearch("MIME-Version: 1.0", "Content-Type: multipart/mixed; boundary=aussen", "", "--aussen",
                "Content-Type: multipart/alternative; boundary=mitte", "",
                "--mitte", "Content-Type: text/plain", "", "Nichts von Belang.",
                "--mitte", "Content-Type: message/rfc822", "", inner, "--mitte--",
                "--aussen--", "");
        Assert.Equal(AttachmentSearch.Hit, found);
    }

    /// <summary>
    /// A part of HTML: the name with a character reference and split by an inline tag is found; a picture part is not read as a
    /// picture (as a picture on a page is not), so the message that holds the name in none of its bytes is searched and clean.
    /// </summary>
    [Fact]
    public void Mime_HtmlPart_TagsAndCharacterReferences_Found_APicturePartIsNoText()
    {
        static bool Has(string? text) => text?.Contains("Jürgen Mustermann", StringComparison.Ordinal) == true;
        string[] head = ["MIME-Version: 1.0", "Content-Type: multipart/related; boundary=b1", "", "--b1", "Content-Type: text/html; charset=us-ascii", ""];
        string[] picture = ["--b1", "Content-Type: image/png", "Content-Transfer-Encoding: base64", "", "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==", "--b1--", ""];
        string[] with = [.. head, "<html><body><p>Sehr geehrter Herr <b>J&uuml;rgen</b> Mustermann,</p></body></html>", .. picture];
        string[] without = [.. head, "<html><body><p>Guten Tag,</p></body></html>", .. picture];
        Assert.Equal(AttachmentSearch.Hit, AttachmentText.Search(Encoding.ASCII.GetBytes(string.Join("\r\n", with)), Has));
        Assert.Equal(AttachmentSearch.NoHit, AttachmentText.Search(Encoding.ASCII.GetBytes(string.Join("\r\n", without)), Has));
    }

    /// <summary>
    /// What cannot be taken apart or decoded is said so, never counted as clean: a transfer encoding or a character set that is not known,
    /// multipart content without its boundary or without a boundary line, a fragment of a divided message (RFC 2046, 5.2.2), nesting
    /// beyond the limit, more parts than the limit, and a text that is no entity but names an encoding on a line of its own (several
    /// messages in one file).
    /// </summary>
    [Theory]
    [InlineData("unknown encoding")]
    [InlineData("unknown character set")]
    [InlineData("no boundary")]
    [InlineData("no boundary line")]
    [InlineData("partial")]
    [InlineData("nesting")]
    [InlineData("parts")]
    [InlineData("several messages")]
    public void Mime_WhatCannotBeDecoded_IsNotSearchable(string what)
    {
        var encoded = MimeBase64("Die Abrechnung fuer " + MimeName + " liegt bei.\r\n");
        var message = what switch
        {
            "unknown encoding" => string.Join("\r\n", "MIME-Version: 1.0", "Content-Type: text/plain", "Content-Transfer-Encoding: x-uuencode", "", "begin 644 a.txt", "end", ""),
            "unknown character set" => string.Join("\r\n", "MIME-Version: 1.0", "Content-Type: text/plain; charset=x-erfunden-1", "Content-Transfer-Encoding: base64", "", MimeBase64("Guten Tag.\r\n"), ""),
            "no boundary" => string.Join("\r\n", "MIME-Version: 1.0", "Content-Type: multipart/mixed", "", "--a", "Content-Transfer-Encoding: base64", "", encoded, "--a--", ""),
            "no boundary line" => string.Join("\r\n", "MIME-Version: 1.0", "Content-Type: multipart/mixed; boundary=a", "", "Content-Transfer-Encoding: base64", "", encoded, ""),
            "partial" => string.Join("\r\n", "MIME-Version: 1.0", "Content-Type: message/partial; id=\"abc@beispiel.invalid\"; number=2; total=3", "", encoded[..(encoded.Length / 2)], ""),
            "nesting" => Nested(MimeMessage.MaxNesting + 1),
            "parts" => string.Join("\r\n", ["MIME-Version: 1.0", "Content-Type: multipart/mixed; boundary=a", "",
                .. Enumerable.Repeat<string[]>(["--a", "", "Teil"], MimeMessage.MaxParts).SelectMany(p => p),
                "--a", "Content-Transfer-Encoding: base64", "", encoded, "--a--", ""]),
            _ => string.Join("\r\n", "From absender@beispiel.invalid Fri Nov 13 10:00:00 2026", "Subject: eins", "", "Text.", "",
                "From absender@beispiel.invalid Fri Nov 13 10:05:00 2026", "Subject: zwei", "MIME-Version: 1.0", "Content-Type: text/plain",
                "Content-Transfer-Encoding: base64", "", encoded, ""),
        };
        Assert.False(MimeHas(message));
        Assert.Equal(AttachmentSearch.NotSearchable, AttachmentText.Search(Encoding.ASCII.GetBytes(message), MimeHas));

        // No boundary begins another one: a delimiter line is told by its beginning (RFC 2046, 5.1.1).
        static string Nested(int levels)
        {
            var text = new StringBuilder("MIME-Version: 1.0\r\n");
            for (var i = 0; i < levels; i++) text.Append("Content-Type: multipart/mixed; boundary=g").Append(i).Append("x\r\n\r\n--g").Append(i).Append("x\r\n");
            text.Append("Content-Transfer-Encoding: base64\r\n\r\n").Append(MimeBase64("Fuer " + MimeName + ".\r\n")).Append("\r\n");
            for (var i = levels - 1; i >= 0; i--) text.Append("--g").Append(i).Append("x--\r\n");
            return text.ToString();
        }
    }

    /// <summary>
    /// Gegenfall: what is searched and does not hold the words is clean — a message whose parts are all decoded, a
    /// text that only speaks about header fields, and the description of content that lies elsewhere (RFC 2046, 5.2.3: nothing is fetched).
    /// </summary>
    [Theory]
    [InlineData("decoded")]
    [InlineData("prose")]
    [InlineData("external body")]
    public void Mime_SearchedAndWithoutTheWords_NoHit(string what)
    {
        var message = what switch
        {
            "decoded" => string.Join("\r\n", "MIME-Version: 1.0", "Subject: =?utf-8?Q?Gr=C3=BC=C3=9Fe?=", "Content-Type: multipart/alternative; boundary=a", "",
                "--a", "Content-Type: text/plain; charset=utf-8", "Content-Transfer-Encoding: base64", "", MimeBase64("Guten Tag,\r\nalles Weitere am Telefon.\r\n"),
                "--a", "Content-Type: text/html; charset=utf-8", "Content-Transfer-Encoding: quoted-printable", "", "<p>Guten Tag,<br>alles Weitere am Tele=", "fon.</p>",
                "--a--", ""),
            "prose" => string.Join("\r\n", "Notiz zur Ablage", "", "Im Kopf der Nachricht stand Content-Type: text/plain, mehr nicht.", ""),
            _ => string.Join("\r\n", "MIME-Version: 1.0", "Content-Type: message/external-body; access-type=local-file; name=\"/tmp/bericht.txt\"", "",
                "Content-Type: text/plain", "Content-ID: <bericht@beispiel.invalid>", "", ""),
        };
        Assert.Equal(AttachmentSearch.NoHit, AttachmentText.Search(Encoding.ASCII.GetBytes(message), MimeHas));
    }

    /// <summary>
    /// A page of HTML inside an archive is read like the HTML part of a message: the name behind a character reference is found.
    /// </summary>
    [Fact]
    public void Archive_HtmlEntry_CharacterReferencesResolved_Found()
    {
        static bool Has(string? text) => text?.Contains("Jürgen Mustermann", StringComparison.Ordinal) == true;
        using var packed = new MemoryStream();
        using (var archive = new ZipArchive(packed, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = archive.CreateEntry("seite.html").Open())
            entry.Write("<html><body><p>Herr J&uuml;rgen <i>Mustermann</i></p></body></html>"u8);
        Assert.Equal(AttachmentSearch.Hit, AttachmentText.Search(packed.ToArray(), Has));
    }

    /// <summary>
    /// RFC 2046, 5.1.1: preamble and epilogue of a multipart body are no parts and a reader does not show them — but the file holds them.
    /// Inside an encoded message the search of the raw text does not see them, so they are searched as text of their own.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Mime_PreambleAndEpilogueOfAnEncodedMessage_Found(bool preamble)
    {
        var inner = string.Join("\r\n",
            "MIME-Version: 1.0", "Content-Type: multipart/mixed; boundary=in", "",
            preamble ? "Vermerk fuer " + MimeName : "Vorspann", "--in", "", "Guten Tag.", "--in--", preamble ? "Nachspann" : "Vermerk fuer " + MimeName, "");
        var message = string.Join("\r\n",
            "MIME-Version: 1.0", "Content-Type: message/global", "Content-Transfer-Encoding: base64", "", MimeBase64(inner), "");
        Assert.False(MimeHas(message));
        Assert.Equal(AttachmentSearch.Hit, AttachmentText.Search(Encoding.ASCII.GetBytes(message), MimeHas));
    }

    /// <summary>
    /// A part that calls itself text and is an archive is searched as the file it is; and a message that lies in an archive is taken
    /// apart like one that is attached itself.
    /// </summary>
    [Fact]
    public void Mime_ATextPartThatIsAnArchive_AndAMessageInAnArchive_Searched()
    {
        using var packed = new MemoryStream();
        using (var archive = new ZipArchive(packed, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = archive.CreateEntry("vermerk.txt").Open())
            entry.Write(Encoding.UTF8.GetBytes("Vermerk fuer " + MimeName));
        var message = string.Join("\r\n",
            "MIME-Version: 1.0", "Content-Type: text/plain", "Content-Transfer-Encoding: base64", "",
            Convert.ToBase64String(packed.ToArray(), Base64FormattingOptions.InsertLineBreaks), "");
        Assert.False(MimeHas(message));
        Assert.Equal(AttachmentSearch.Hit, AttachmentText.Search(Encoding.ASCII.GetBytes(message), MimeHas));

        var mail = string.Join("\r\n", "MIME-Version: 1.0", "Content-Type: text/plain; charset=utf-8", "Content-Transfer-Encoding: base64", "",
            MimeBase64("Die Abrechnung fuer " + MimeName + " liegt bei.\r\n"), "");
        using var outer = new MemoryStream();
        using (var archive = new ZipArchive(outer, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = archive.CreateEntry("post/nachricht.eml", CompressionLevel.NoCompression).Open())
            entry.Write(Encoding.ASCII.GetBytes(mail));
        Assert.False(MimeHas(Encoding.Latin1.GetString(outer.ToArray())));
        Assert.Equal(AttachmentSearch.Hit, AttachmentText.Search(outer.ToArray(), MimeHas));
    }

    /// <summary>
    /// A message built to keep the search busy is read in time that grows with its length, not with its square: a header value of very
    /// many beginnings of encoded words without an end, a header field of very many continuation lines, and a page of HTML of very many
    /// „&lt;“ without a „&gt;“. Each is four megabytes; read with a pass over the rest for every beginning, any of them takes minutes.
    /// </summary>
    [Theory]
    [InlineData("words")]
    [InlineData("continuation lines")]
    [InlineData("tags")]
    public void Mime_MessageBuiltToKeepTheSearchBusy_ReadInLinearTime(string what)
    {
        const int Size = 4 << 20;
        var text = new StringBuilder("MIME-Version: 1.0\r\n", Size + 200);
        switch (what)
        {
            case "words":
                text.Append("Content-Type: text/plain\r\nSubject: ");
                while (text.Length < Size) text.Append("=?a?B?x");
                text.Append("\r\n\r\nGuten Tag.\r\n");
                break;
            case "continuation lines":
                text.Append("Content-Type: text/plain\r\nSubject: a\r\n");
                while (text.Length < Size) text.Append(" b\r\n");
                text.Append("\r\nGuten Tag.\r\n");
                break;
            default:
                text.Append("Content-Type: text/html\r\n\r\n");
                while (text.Length < Size) text.Append("<a ");
                break;
        }
        var data = Encoding.ASCII.GetBytes(text.ToString());
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(AttachmentSearch.NoHit, AttachmentText.Search(data, MimeHas));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"{what}: {watch.Elapsed.TotalSeconds:0.0} s");
    }

    /// <summary>
    /// RFC 2047, 2 (an encoded word ends with „?=“ and holds no white space): a header value of very many beginnings of encoded words
    /// without an end, followed by a space and a word — every beginning would be read up to that space. Read in time that grows with the
    /// length of the value: four times the beginnings take less than eight times as long, in the header of the message and in the header of
    /// a part of an enclosed message (docs/FEHLERGEDAECHTNIS.md, No. 1402).
    /// </summary>
    [Theory]
    [Trait(TestKind.Name, TestKind.Time)]
    [InlineData(false)]
    [InlineData(true)]
    public void Mime_ManyBeginningsOfEncodedWordsBeforeASpace_ReadInLinearTime(bool enclosed)
    {
        TimeSpan Search(int size)
        {
            var text = new StringBuilder("MIME-Version: 1.0\r\n", size + 400);
            if (enclosed)
                text.Append("Content-Type: multipart/mixed; boundary=b1\r\n\r\n--b1\r\nContent-Type: message/rfc822\r\n\r\n")
                    .Append("Content-Type: multipart/alternative; boundary=b2\r\n\r\n--b2\r\n");
            text.Append("Content-Type: text/plain\r\nSubject: ");
            while (text.Length < size) text.Append("=?a?B?x");
            text.Append(" Ende\r\n\r\nGuten Tag.\r\n");
            var data = Encoding.ASCII.GetBytes(text.ToString());
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Assert.Equal(AttachmentSearch.NoHit, AttachmentText.Search(data, MimeHas));
            return watch.Elapsed;
        }
        Search(4 << 10);   // the code paths compiled before the clock runs
        // the fastest of three runs each: one pause of the machine is no growth (docs/FEHLERGEDAECHTNIS.md, Nos. 1441 and 1493)
        var small = Enumerable.Range(0, 3).Min(_ => Search(64 << 10));
        var large = Enumerable.Range(0, 3).Min(_ => Search(256 << 10));
        Assert.True(large < 8 * small + TimeSpan.FromMilliseconds(200), $"64 KB {small.TotalMilliseconds:0} ms, 256 KB {large.TotalMilliseconds:0} ms");
    }

    /// <summary>The texts of the textual pieces a message is taken apart into, in their order.</summary>
    private static List<string> MimeTexts(params string[] lines) =>
        [.. MimeMessage.Read(Encoding.Latin1.GetBytes(string.Join("\r\n", lines)))!.Where(p => p.Kind == MimePieceKind.Text).Select(p => p.Text!)];

    /// <summary>
    /// RFC 2046, 5.1.1: the line break before a boundary line belongs to the boundary, not to the part before it — a part ends without
    /// it, and only an empty line before the boundary leaves a line break at the end of the part. And the boundary followed by two more
    /// hyphens closes the body: what follows is the epilogue, not a further part, even where it looks like one (here: like a fragment of
    /// a divided message, which as a part would make the message not searchable).
    /// </summary>
    [Fact]
    public void Mime_LineBreakBeforeTheBoundaryBelongsToIt_AndTheClosingLineEndsTheParts()
    {
        Assert.Equal(["Guten Tag.", "Zweiter Teil.\r\n"], MimeTexts("MIME-Version: 1.0", "Content-Type: multipart/mixed; boundary=xyz", "",
            "--xyz", "", "Guten Tag.", "--xyz", "", "Zweiter Teil.", "", "--xyz--"));

        string[] closed = ["MIME-Version: 1.0", "Content-Type: multipart/mixed; boundary=xyz", "", "--xyz", "", "Guten Tag.", "--xyz--",
            "Content-Type: message/partial; id=\"abc@beispiel.invalid\"; number=2; total=3", "", "Rest.", ""];
        Assert.Equal(AttachmentSearch.NoHit, MimeSearch(closed));
        Assert.Equal(2, MimeTexts(closed).Count);   // the part and the epilogue
    }

    /// <summary>
    /// RFC 2046, 5.1.2: multipart content that was cut off inside multipart content — the inner body lacks its closing line, the boundary
    /// of the outer one ends it. The last inner part runs up to there and is decoded; the outer part behind it is read as well.
    /// </summary>
    [Fact]
    public void Mime_InnerBodyWithoutItsClosingLine_EndsAtTheOuterBoundary()
    {
        static bool Other(string? text) => text?.Contains("Max Mustermann", StringComparison.Ordinal) == true;
        string[] message = ["MIME-Version: 1.0", "Content-Type: multipart/mixed; boundary=aussen", "",
            "--aussen", "Content-Type: multipart/mixed; boundary=innen", "",
            "--innen", "", "Erster innerer Teil.",
            "--innen", "Content-Transfer-Encoding: base64", "", MimeBase64("Fuer " + MimeName + ".\r\n"),
            "--aussen", "Content-Transfer-Encoding: base64", "", MimeBase64("Kopie an Max Mustermann.\r\n"), "--aussen--", ""];
        Assert.Equal(AttachmentSearch.Hit, MimeSearch(message));
        Assert.Equal(AttachmentSearch.Hit, AttachmentText.Search(Encoding.ASCII.GetBytes(string.Join("\r\n", message)), Other));
    }

    /// <summary>
    /// What a composer must not write and the search reads all the same (docs/normabgleich/sonderregeln.md, S-A A298), and what it
    /// does not choose between: a transfer encoding on the multipart entity itself (RFC 2046, 5.1) is decoded before the body is taken
    /// apart; of the versions of multipart/alternative (5.1.4) each is searched, the first and plainest too — all of them leave with the
    /// file; a part of an unknown subtype of message (5.2.4) is searched as a file of its own; and what stands behind the header fields
    /// in the body of message/external-body (5.2.3) is searched as text, also inside an encoded message.
    /// </summary>
    [Theory]
    [InlineData("encoded multipart")]
    [InlineData("first alternative")]
    [InlineData("unknown message subtype")]
    [InlineData("phantom body")]
    public void Mime_WhatAComposerMustNotWrite_AndEveryVersion_Searched(string what)
    {
        var encoded = MimeBase64("Fuer " + MimeName + ".\r\n");
        var message = what switch
        {
            "encoded multipart" => string.Join("\r\n", "MIME-Version: 1.0", "Content-Type: multipart/mixed; boundary=b", "Content-Transfer-Encoding: base64", "",
                MimeBase64(string.Join("\r\n", "--b", "", "Fuer " + MimeName + ".", "--b--", "")), ""),
            "first alternative" => string.Join("\r\n", "MIME-Version: 1.0", "Content-Type: multipart/alternative; boundary=b", "",
                "--b", "Content-Type: text/plain", "Content-Transfer-Encoding: base64", "", encoded,
                "--b", "Content-Type: text/html", "", "<p>Guten Tag.</p>", "--b--", ""),
            "unknown message subtype" => string.Join("\r\n", "MIME-Version: 1.0", "Content-Type: multipart/mixed; boundary=b", "",
                "--b", "Content-Type: message/x-erfunden", "", "Subject: Ablage", "MIME-Version: 1.0", "Content-Transfer-Encoding: base64", "", encoded, "--b--", ""),
            _ => string.Join("\r\n", "MIME-Version: 1.0", "Content-Type: message/global", "Content-Transfer-Encoding: base64", "",
                MimeBase64(string.Join("\r\n", "MIME-Version: 1.0", "Content-Type: message/external-body; access-type=mail-server; server=\"ablage@beispiel.invalid\"", "",
                    "Content-Type: text/plain", "", "senden an " + MimeName, "")), ""),
        };
        Assert.False(MimeHas(message));
        Assert.Equal(AttachmentSearch.Hit, AttachmentText.Search(Encoding.ASCII.GetBytes(message), MimeHas));
    }

    /// <summary>
    /// A picture part holds no text to read, but words that stand in its bytes as they are — a text block, a metadata packet — are
    /// found; the part is base64, so the raw message does not show them.
    /// </summary>
    [Fact]
    public void Mime_PicturePart_WordsInItsBytes_Found()
    {
        byte[] picture = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 23, .. "tEXtAuthor\0"u8, .. Encoding.Latin1.GetBytes(MimeName), 0, 0, 0, 0];
        var message = string.Join("\r\n", "MIME-Version: 1.0", "Content-Type: multipart/related; boundary=b1", "",
            "--b1", "Content-Type: text/plain", "", "Siehe Bild.",
            "--b1", "Content-Type: image/png", "Content-Transfer-Encoding: base64", "", Convert.ToBase64String(picture, Base64FormattingOptions.InsertLineBreaks), "--b1--", "");
        Assert.False(MimeHas(message));
        Assert.Equal(AttachmentSearch.Hit, AttachmentText.Search(Encoding.ASCII.GetBytes(message), MimeHas));
    }

    /// <summary>
    /// The two messages RFC 2046 shows as examples, rebuilt with invented content. 5.1.1: a preamble, a part without header fields
    /// (plain text in US-ASCII by default) that ends without a line break, a part with a named character set that ends with one, an
    /// epilogue (preamble and epilogue are no content; they are handed on as they stand). 5.1.5: a digest whose parts carry no Content-Type and are messages by default — their header fields are read as those
    /// of messages, their bodies as text.
    /// </summary>
    [Fact]
    public void Mime_TheTwoExampleMessagesOfTheStandard_TakenApartAsDescribed()
    {
        Assert.Equal(["Vorspann fuer Leser ohne MIME.\r\n", "Text ohne Kopfzeilen,\r\nohne Zeilenende am Schluss.", "Text mit Zeichensatz\r\nund Zeilenende.\r\n", "Nachspann.\r\n"],
            MimeTexts("From: absender@beispiel.invalid", "To: empfang@beispiel.invalid", "Subject: Beispiel", "MIME-Version: 1.0",
                "Content-type: multipart/mixed; boundary=\"einfache grenze\"", "",
                "Vorspann fuer Leser ohne MIME.", "--einfache grenze", "", "Text ohne Kopfzeilen,", "ohne Zeilenende am Schluss.",
                "--einfache grenze", "Content-type: text/plain; charset=us-ascii", "", "Text mit Zeichensatz", "und Zeilenende.", "",
                "--einfache grenze--", "Nachspann.", ""));

        var digest = MimeMessage.Read(Encoding.ASCII.GetBytes(string.Join("\r\n",
            "From: verteiler@beispiel.invalid", "MIME-Version: 1.0", "Subject: Sammlung", "Content-Type: multipart/digest; boundary=\"---- grenze\"", "",
            "------ grenze", "", "From: eins@beispiel.invalid", "Subject: =?utf-8?B?RXJzdGUgTmFjaHJpY2h0?=", "", "Text der ersten.",
            "------ grenze", "", "From: zwei@beispiel.invalid", "Subject: Zweite Nachricht", "", "Text der zweiten.", "------ grenze--", "")))!;
        Assert.DoesNotContain(digest, p => p.Kind == MimePieceKind.Undecodable);
        var headers = digest.Where(p => p.Kind == MimePieceKind.Header).Select(p => p.Text!).ToList();
        Assert.Equal(3, headers.Count);
        Assert.Contains("subject: Erste Nachricht", headers[1], StringComparison.Ordinal);
        Assert.Contains("subject: Zweite Nachricht", headers[2], StringComparison.Ordinal);
        Assert.Equal(["Text der ersten.", "Text der zweiten."], digest.Where(p => p.Kind == MimePieceKind.Text).Select(p => p.Text!));
    }

    /// <summary>
    /// A message whose lines end with a line feed alone — saved on a system with other line ends — is taken apart like one with
    /// CR LF: header fields, boundary lines and the soft line break of quoted-printable (docs/normabgleich/sonderregeln.md, S-A A302).
    /// </summary>
    [Fact]
    public void Mime_LineEndsOfLineFeedAlone_TakenApartAlike()
    {
        var message = string.Join("\n", "MIME-Version: 1.0", "Subject: Abrechnung", " fuer Mai", "Content-Type: multipart/mixed; boundary=xyz", "",
            "--xyz", "Content-Type: text/plain; charset=iso-8859-1", "Content-Transfer-Encoding: quoted-printable", "",
            "Die Abrechnung geht an Erika Muster=", "mann.", "--xyz", "Content-Transfer-Encoding: base64", "", MimeBase64("Kopie an Max Mustermann.\n"), "--xyz--", "");
        Assert.DoesNotContain('\r', message);
        Assert.False(MimeHas(message));
        Assert.Equal(AttachmentSearch.Hit, AttachmentText.Search(Encoding.ASCII.GetBytes(message), MimeHas));
        Assert.Equal(AttachmentSearch.Hit, AttachmentText.Search(Encoding.ASCII.GetBytes(message), t => t?.Contains("Max Mustermann", StringComparison.Ordinal) == true));
    }

    /// <summary>
    /// Header fields and text without a named character set are US-ASCII by the rule; bytes above 127 in them are read all the same —
    /// as UTF-8 where that is valid, byte for byte otherwise (docs/normabgleich/sonderregeln.md, S-A A300). The message lies encoded
    /// in another one, so only the pieces show the name.
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Mime_EightBitBytesWithoutACharacterSet_ReadAsUtf8OrByteForByte(bool utf8, bool header)
    {
        static bool Has(string? text) => text?.Contains("René Mustermann", StringComparison.Ordinal) == true;
        var inner = string.Join("\r\n", "MIME-Version: 1.0", header ? "Subject: Abrechnung René Mustermann" : "Subject: Abrechnung", "Content-Type: text/plain", "",
            header ? "Siehe Betreff." : "Für René Mustermann.", "");
        var bytes = (utf8 ? Encoding.UTF8 : Encoding.Latin1).GetBytes(inner);
        var message = string.Join("\r\n", "MIME-Version: 1.0", "Content-Type: message/global", "Content-Transfer-Encoding: base64", "",
            Convert.ToBase64String(bytes, Base64FormattingOptions.InsertLineBreaks), "");
        Assert.Equal(AttachmentSearch.Hit, AttachmentText.Search(Encoding.ASCII.GetBytes(message), Has));
    }
}
