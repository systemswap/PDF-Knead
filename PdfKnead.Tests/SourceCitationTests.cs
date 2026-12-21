using System.Text;
using System.Text.RegularExpressions;

namespace PdfKnead.Tests;

/// <summary>
/// Comments of the program cite clauses, tables and annexes of many norms. A bare number is ambiguous once more than one norm is
/// implemented, so every citation in a comment has to stand behind the name of its norm: the designation of a norm in the same
/// comment block before it or in its own sentence, or a format word directly before it. The test reads the sources of the program
/// and fails for each citation that names none.
/// </summary>
public sealed class SourceCitationTests
{
    /// <summary>
    /// The designation of a norm: it names every citation behind it in the comment block and every citation of its sentence.
    /// </summary>
    private static readonly Regex Norm = new(
        @"ISO(?:/IEC|/TS|/TR)? \d+|IEC \d+|ITU-T [A-Z]\.\d+|ITU-R BT\.\d+|RFC \d+|\bTN \d+|UAX #\d+|UTS #\d+|UTR #\d+|PDF/(?:A|UA|X|E|VT)|ETSI|\bEN \d{4,5}|" +
        @"ICC\.\d|Unicode Standard|FIPS|NIST|PKCS|WCAG|Matterhorn|W3C|ECMA|eIDAS|Arlington|Mopria|PWG|TR-ESOR|BSI TR-\d+|PIMA ?\d+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// A word for a format, or the name of a document of the project: prose uses these words for the thing itself, so they name a
    /// citation only when they stand directly before it, within the same parenthesis or without one.
    /// </summary>
    private static readonly Regex Format = new(
        @"XMP|OpenType|TrueType|TIFF|Unicode|UCD|ICC|JFIF|Exif|ZUGFeRD|Factur-X|XRechnung|eSCL|SANE|TWAIN|WIA|GS1|PNG|JPEG|JBIG2|CFF|" +
        @"Type ?[123]\b|PostScript|CCITT|zlib|Deflate|Adobe|PAdES|CAdES|CMS\b|IPP\b|" +
        @"KONZEPT|PRUEFUNGEN|ARBEITSWEISE|AUFBAU|PLAN\b|FEHLERGEDAECHTNIS|ENTSCHEIDUNGEN|docs/|\.md\b|\.txt\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>The words at most between a format word and the citation it names.</summary>
    private const int Near = 4;

    /// <summary>A product or library before a number: the number is its version, not a clause.</summary>
    private static readonly Regex Versioned = new(@"(?:PDF-Knead|Avalonia|\.NET|SDK|UCD|[Vv]ersions?(?: \w+)?|[Rr]elease) \(?$", RegexOptions.Compiled);

    private const string Number = @"\d{1,2}(?:\.\d{1,2})";

    /// <summary>
    /// The forms of a citation: a parenthesis that holds nothing but a clause number (and what narrows it), a parenthesis that begins
    /// with one, a keyword with a number, and a free clause number of at least three parts — each also for the clause of an annex.
    /// </summary>
    private static readonly Regex Cite = new(
        @"(?<paren>(?<![\w)\]])\((?:§ ?)?(?:" + Number + @"{1,5}|[A-Q]\.\d{1,2}(?:\.\d{1,2}){0,4})(?:,? (?:sentences?|Table|Figure|NOTE|EXAMPLE|step|rule) [\w–-]+)*\))" +
        @"|(?<open>(?<![\w)\]])\((?:§ ?)?" + Number + @"{1,5}(?=[;,] ))" +
        @"|(?<![\w.])(?<kw>(?:§ ?|[Ss]ections? |[Cc]lauses? |[Ss]ubclauses? |Annex |Table |Figure |Abschnitt )(?:[A-Z]\.)?\d+(?:\.\d+)*\b|Annex [A-Z]\b(?:\.\d+)*)" +
        @"|(?<![\w.,-])(?<num>" + Number + @"{2,5}|[A-Q]\.\d{1,2}(?:\.\d{1,2}){1,4})(?![\w-]|\.\d)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>A second spelling of a norm that has one name in the comments.</summary>
    private static readonly Regex SecondSpelling = new(
        @"ISO/IEC 15444-[12]\b(?!\d)|ISO/IEC 10918-1\b|ISO/IEC 14492\b" +
        @"|(?<!ITU-T )(?<!Rec\. )(?<![\w./#-])(?:T\.(?:4|6|42|81|83|87[12]|88|80[0-3])|H\.273|X\.(?:509|680|690))(?![\w-]|\.\d)" +
        @"|(?<!ITU-R )(?<![\w./#-])BT\.\d{3,4}\b|(?<!ETSI )(?<![\w./#-])EN 3\d\d \d{3}|\bPKCS#\d|\bRFC\d{3,4}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FormatVersion = new(@"^\((?:1\.\d|2\.0)\)$", RegexOptions.Compiled);
    private static readonly Regex BelowOne = new(@"^\(?0\.", RegexOptions.Compiled);
    /// <summary>A paragraph of a law („§ 14 Abs. 4 or § 14a UStG“): the abbreviation of the law follows.</summary>
    private static readonly Regex LawParagraph = new(
        @"^§§? ?\d+\w?(?:(?:,| or| und)? (?:§ ?)?\d+\w?| Abs\. ?\d+| Nr\. ?\d+| Satz \d+)* [A-Z]\w*[A-Z]\w*", RegexOptions.Compiled);
    private static readonly Regex SentenceEnd = new(@"(?<=[.;:])\s", RegexOptions.Compiled);
    private static readonly Regex SentenceBreak = new(@"[.;:]\s", RegexOptions.Compiled);

    /// <summary>The folders of the projects of the program: every folder with a project file that is not a test project.</summary>
    private static IEnumerable<string> Projects(string root) =>
        Directory.EnumerateDirectories(root)
            .Where(folder => !Path.GetFileName(folder).EndsWith(".Tests", StringComparison.Ordinal) && Directory.EnumerateFiles(folder, "*.csproj").Any())
            .Order(StringComparer.Ordinal);

    [Fact]
    public void Comments_NameTheNormOfEveryClauseTheyCite()
    {
        var root = Root();
        var faults = new List<string>();
        var projects = Projects(root).ToList();
        Assert.True(projects.Count >= 8, "Projekte des Programms nicht gefunden unter " + root);
        foreach (var folder in projects)
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Contains("/obj/") || relative.Contains("/bin/")) continue;
                foreach (var (line, citation) in Faults(File.ReadAllLines(file))) faults.Add($"{relative}:{line}: {citation}");
            }
        }
        Assert.True(faults.Count == 0,
            $"{faults.Count} Abschnittszitate in Kommentaren nennen ihre Norm nicht (im selben Kommentar davor oder im selben Satz):\n" +
            string.Join("\n", faults.Take(200)));
    }

    /// <summary>
    /// A norm has one name in the comments. Where two bodies publish the same text, the comments use the name the counts of the norm
    /// comparison use (ITU-T T.800 for ISO/IEC 15444-1, ITU-T T.801 for ISO/IEC 15444-2, ITU-T T.81 for ISO/IEC 10918-1, ITU-T T.88
    /// for ISO/IEC 14492); a recommendation carries its body (ITU-T, ITU-R), a European norm of ETSI its publisher, and a number is
    /// set off from its series (RFC 3161, PKCS #7). The second spellings are not names the citation rule accepts, so a comment that
    /// used one would leave its citations unnamed without anyone seeing why.
    /// </summary>
    [Fact]
    public void Comments_NameEachNormByOneName()
    {
        var root = Root();
        var faults = new List<string>();
        foreach (var folder in Projects(root))
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Contains("/obj/") || relative.Contains("/bin/")) continue;
                foreach (var block in Blocks(File.ReadAllLines(file)))
                    foreach (var (line, text) in block)
                        foreach (Match match in SecondSpelling.Matches(text))
                            faults.Add($"{relative}:{line}: {match.Value}");
            }
        }
        Assert.True(faults.Count == 0,
            $"{faults.Count} Normnamen in einer zweiten Schreibweise (ITU-T T.800 statt ISO/IEC 15444-1, „ITU-T “ vor T.81, „ETSI “ vor EN 319 …, RFC 3161, PKCS #7):\n" +
            string.Join("\n", faults.Take(200)));
    }

    [Theory]
    [InlineData("the box (ISO/IEC 15444-1, I.5.3)", 1)]
    [InlineData("the box (ITU-T T.800, I.5.3) and HTJ2K (ISO/IEC 15444-15)", 0)]
    [InlineData("the scan (T.81, B.2.3), the matrix of BT.709 and H.273", 3)]
    [InlineData("the scan (ITU-T T.81, B.2.3), the matrix of ITU-R BT.709 and ITU-T H.273; the test JpxTests.T800_8", 0)]
    [InlineData("EN 319 102-1, RFC3161, PKCS#7", 3)]
    [InlineData("ETSI EN 319 102-1, RFC 3161, PKCS #7, Annex H.1", 0)]
    public void SecondSpelling_IsFound(string comment, int expected) => Assert.Equal(expected, SecondSpelling.Matches(comment).Count);

    /// <summary>The rule on small examples: what counts as a citation, what names it, and what is none.</summary>
    [Theory]
    [InlineData("// The key is required (7.5.5).", 1)]
    [InlineData("// The key is required (ISO 32000-2, 7.5.5).", 0)]
    [InlineData("// ISO 32000-2: the trailer.\n// The key is required (7.5.5).", 0)]
    [InlineData("// ISO 32000-2: the trailer.\nvar a = 1; // required (7.5.5)", 1)]
    [InlineData("var a = 1; // Table 22 of ISO 32000-2", 0)]
    [InlineData("// see Table 22", 1)]
    [InlineData("// follows 8.6.5.3 for the gamut", 1)]
    [InlineData("// since PDF (1.5), the factor 0.5, the weight (0.6) and Math.Round(2.5)", 0)]
    [InlineData("var text = \"// (7.5.5)\";", 0)]
    [InlineData("// see https://example.org/a (no clause)", 0)]
    [InlineData("// Annex E of the format; (12.8.1) too", 2)]
    [InlineData("// Subset of a TrueType font for embedding (9.9)", 1)]
    [InlineData("// the table (OpenType cmap 9.4.2); then 9.4.3.1 as well", 0)]
    [InlineData("// the cmap of OpenType (9.4.2)", 1)]
    [InlineData("// a Type 3 glyph (see 9.6.4.1 for the procedure)", 1)]
    [InlineData("// an embedded file (6.8; ISO 19005-4, 6.9)", 1)]
    [InlineData("// the scan header (B.2.3) and G.1.2.1", 2)]
    [InlineData("// the scan header (ITU-T T.81, B.2.3) and G.1.2.1", 0)]
    [InlineData("// the plan (docs/ABLAUFPLAN.md, 9.4.2)", 0)]
    [InlineData("// read as before (7.3.10; docs/FEHLERGEDAECHTNIS.md, No. 12)", 1)]
    [InlineData("// since PDF-Knead 1.3.0 and UCD 16.0.0", 0)]
    [InlineData("// the version before 2.0.1 of the format", 0)]
    [InlineData("// a detail of § 14 Abs. 4 or § 14a UStG; §§ 14 Abs. 4, 14a UStG; § 31 Abs. 4 UStDV", 0)]
    [InlineData("// the title („Gesetz, § 5“) of the code", 0)]
    public void Rule_CountsACitationOnlyWithoutANorm(string source, int expected) =>
        Assert.Equal(expected, Faults(source.Split('\n')).Count);

    /// <summary>The citations of a source that name no norm, each with its line.</summary>
    private static List<(int Line, string Citation)> Faults(IReadOnlyList<string> lines)
    {
        var faults = new List<(int, string)>();
        foreach (var block in Blocks(lines))
        {
            var text = new StringBuilder();
            var starts = new List<(int At, int Line)>();
            foreach (var (line, comment) in block)
            {
                starts.Add((text.Length, line));
                text.Append(comment).Append(' ');
            }
            var all = text.ToString();
            var named = false;   // a citation before in this block stood behind a format word
            foreach (Match match in Cite.Matches(all))
            {
                var at = match.Index;
                if (match.Groups["paren"].Success && FormatVersion.IsMatch(match.Value)) continue;   // a version of the format
                if (BelowOne.IsMatch(match.Value)) continue;                                           // a value below one
                if (LawParagraph.IsMatch(all[at..])) continue;                                         // a paragraph of a law
                if (at > 0 && "„“\"”'".Contains(all[at - 1])) continue;                                // quoted: an example value
                if (at > 0 && all.LastIndexOf('„', at - 1) > all.LastIndexOf('“', at - 1)) continue;   // inside a quotation
                var before = all[..at];
                if (Versioned.IsMatch(before)) continue;                                               // the version of a product
                var sentence = SentenceEnd.Split(all[at..], 2)[0];
                if (Norm.IsMatch(before) || Norm.IsMatch(sentence)) continue;
                // a format word before a parenthesis is prose about the format, not the name of the citation in the parenthesis
                var word = match.Value.StartsWith('(') ? null : Format.Matches(before).LastOrDefault();
                if (word is not null)
                {
                    var between = before[(word.Index + word.Length)..];
                    if (between.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length <= Near && !between.Contains('(') &&
                        !SentenceBreak.IsMatch(between))
                    {
                        named = true;
                        continue;
                    }
                }
                if (named) continue;
                faults.Add((starts.Where(s => s.At <= at).Max(s => s.Line), match.Value));
            }
        }
        return faults;
    }

    /// <summary>
    /// The comment blocks of a source: consecutive whole comment lines are one block, a comment behind code is a block of its own.
    /// </summary>
    private static IEnumerable<List<(int Line, string Text)>> Blocks(IReadOnlyList<string> lines)
    {
        var block = new List<(int, string)>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var at = CommentStart(line);
            if (at >= 0 && line[..at].Trim().Length == 0)
            {
                block.Add((i + 1, line[at..].TrimStart('/').Trim()));
                continue;
            }
            if (block.Count > 0)
            {
                yield return block;
                block = [];
            }
            if (at >= 0) yield return [(i + 1, line[at..].TrimStart('/').Trim())];
        }
        if (block.Count > 0) yield return block;
    }

    /// <summary>The index of the first <c>//</c> outside a string literal (and not the one of an address), or -1.</summary>
    private static int CommentStart(string line)
    {
        var inString = false;
        for (var i = 0; i < line.Length - 1; i++)
        {
            var c = line[i];
            if (c == '\\' && inString)
            {
                i++;
                continue;
            }
            if (c == '"') inString = !inString;
            else if (!inString && c == '/' && line[i + 1] == '/' && (i == 0 || line[i - 1] != ':')) return i;
        }
        return -1;
    }

    /// <summary>
    /// No source file holds a control character other than tab and line end: a search tool takes a file with a zero byte for binary data
    /// and passes over it without a word — a search for a test or a member then finds nothing where there is something, and a diff
    /// shows no lines. A zero byte or another control character in a literal is written as an escape (docs/FEHLERGEDAECHTNIS.md, 1328).
    /// </summary>
    [Fact]
    public void Sources_HoldNoControlCharacters()
    {
        var root = Root();
        var faults = new List<string>();
        var files = 0;
        foreach (var folder in Directory.EnumerateDirectories(root).Where(f => Directory.EnumerateFiles(f, "*.csproj").Any()))
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Contains("/obj/") || relative.Contains("/bin/")) continue;
                if (!relative.EndsWith(".cs", StringComparison.Ordinal) && !relative.EndsWith(".axaml", StringComparison.Ordinal)) continue;
                files++;
                var bytes = File.ReadAllBytes(file);
                var line = 1;
                foreach (var b in bytes)
                {
                    if (b == '\n') line++;
                    else if (b < 0x20 && b != '\t' && b != '\r' || b == 0x7F)
                    {
                        faults.Add($"{relative}:{line}: Steuerzeichen 0x{b:X2}");
                        break;
                    }
                }
            }
        }
        Assert.True(files > 1000, $"nur {files} Quelldateien gelesen unter {root}");
        Assert.True(faults.Count == 0, "Quelldateien mit Steuerzeichen (als Escape schreiben):\n" + string.Join("\n", faults));
    }

    /// <summary>
    /// A documentation block — consecutive lines of documentation comment — describes the one member that follows it: it opens one
    /// summary. A second one is a description left behind when its member moved, was renamed or went; it reads as if it belonged to the
    /// member below and says something else (over all sources, the tests included).
    /// </summary>
    [Fact]
    public void DocumentationBlocks_OpenOneSummary()
    {
        var root = Root();
        var faults = new List<string>();
        var files = 0;
        foreach (var folder in Directory.EnumerateDirectories(root).Where(f => Directory.EnumerateFiles(f, "*.csproj").Any()).Order(StringComparer.Ordinal))
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Contains("/obj/") || relative.Contains("/bin/")) continue;
                files++;
                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    if (!lines[i].TrimStart().StartsWith("///", StringComparison.Ordinal)) continue;
                    var (first, summaries) = (i, 0);
                    for (; i < lines.Length && lines[i].TrimStart().StartsWith("///", StringComparison.Ordinal); i++)
                        summaries += Regex.Matches(lines[i], "<summary>").Count;
                    if (summaries > 1) faults.Add($"{relative}:{first + 1}-{i} ({summaries}) → {(i < lines.Length ? lines[i].Trim() : "")}");
                }
            }
        }
        Assert.True(files > 1000, $"nur {files} Quelldateien gelesen unter {root}");
        Assert.True(faults.Count == 0, $"{faults.Count} Kommentarblöcke mit mehr als einer Zusammenfassung:\n" + string.Join("\n", faults));
    }

    /// <summary>A citation of a table behind the clause that holds it: „12.5.4, Table 168“.</summary>
    private static readonly Regex TableCite = new(@"(?<![\w.-])(?<clause>(?:\d+|[A-Q])(?:\.\d+)+),? Table (?<table>\d+)(?![.\w])", RegexOptions.Compiled);

    /// <summary>
    /// A comment that cites a table of ISO 32000-1 or ISO 32000-2 behind a clause names the clause that holds the table, or one above it
    /// („7.6.2, Table 20“, „7.6, Table 20“): a reader looks for the table there. Two places stand apart („7.6.4.2 and 7.6.2, Table 20“).
    /// The clause of every table comes from the inventory of the norm (docs/normabgleich/auszaehlung/inventar-iso32000-&lt;n&gt;.tsv); the
    /// norm is the last one the comment block names before the citation. The rule on the norm alone let a wrong table number stand
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1479). Over all sources, the tests included.
    /// </summary>
    [Fact]
    public void Comments_CiteATableBehindTheClauseThatHoldsIt()
    {
        var root = Root();
        var held = new Dictionary<string, Dictionary<int, string>>();
        foreach (var part in new[] { "1", "2" })
        {
            var tables = held["ISO 32000-" + part] = [];
            foreach (var c in File.ReadLines(Path.Combine(root, "docs", "normabgleich", "auszaehlung", $"inventar-iso32000-{part}.tsv")).Select(l => l.Split('\t')))
                if (c.Length >= 9 && c[0] == "tabelle" && int.TryParse(c[1], out var number)) tables[number] = c[8];
            Assert.True(tables.Count > 300, $"nur {tables.Count} Tabellen im Inventar von ISO 32000-{part}");
        }
        var (faults, cited) = (new List<string>(), 0);
        foreach (var folder in Directory.EnumerateDirectories(root).Where(f => Directory.EnumerateFiles(f, "*.csproj").Any()).Order(StringComparer.Ordinal))
            foreach (var file in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Contains("/obj/") || relative.Contains("/bin/")) continue;
                foreach (var (line, citation, table, clause) in TableFaults(File.ReadAllLines(file), held, ref cited))
                    faults.Add($"{relative}:{line}: „{citation}“ — Tabelle {table} steht in {clause}");
            }
        Assert.True(cited > 150, $"nur {cited} Tabellenzitate gelesen");
        Assert.True(faults.Count == 0, $"{faults.Count} Tabellenzitate hinter einem Abschnitt, der die Tabelle nicht hält:\n" + string.Join("\n", faults));
    }

    /// <summary>The rule of <see cref="Comments_CiteATableBehindTheClauseThatHoldsIt"/> on a few comments.</summary>
    [Fact]
    public void TableCitations_RuleOnExamples()
    {
        var held = new Dictionary<string, Dictionary<int, string>> { ["ISO 32000-2"] = new() { [20] = "7.6.2", [168] = "12.5.4" }, ["ISO 32000-1"] = new() { [20] = "7.6.1" } };
        var cited = 0;
        List<int> Lines(params string[] comment) => [.. TableFaults(comment, held, ref cited).Select(f => f.Line)];
        Assert.Empty(Lines("// (ISO 32000-2, 7.6.2, Table 20)", "// (ISO 32000-2, 7.6, Table 20; 12.5.4, Table 168)"));
        Assert.Empty(Lines("// (ISO 32000-2, 7.6.4.2 and 7.6.2, Table 20)"));
        Assert.Equal([1], Lines("// (ISO 32000-2, 7.6.4.2, Table 20)"));
        Assert.Equal([2], Lines("// as ISO 32000-1 says (7.6.1, Table 20),", "// and ISO 32000-2 (7.6.1, Table 20)"));
        Assert.Empty(Lines("// (ITU-T T.4, 4.2.1.3.3, Table 4)"));          // another norm
        Assert.Empty(Lines("// (ISO 32000-2, 7.6.2, Table 20; ITU-T T.4, 4.2, Table 4)"));
        Assert.Equal(8, cited);
    }

    /// <summary>The citations of tables in the comments of a source whose clause does not hold the table, by the inventories given.</summary>
    private static IEnumerable<(int Line, string Citation, int Table, string Clause)> TableFaults(IReadOnlyList<string> lines,
        Dictionary<string, Dictionary<int, string>> held, ref int cited)
    {
        var faults = new List<(int, string, int, string)>();
        foreach (var block in Blocks(lines))
        {
            var text = new StringBuilder();
            var starts = new List<(int At, int Line)>();
            foreach (var (line, comment) in block)
            {
                starts.Add((text.Length, line));
                text.Append(comment).Append(' ');
            }
            var all = text.ToString();
            foreach (Match match in TableCite.Matches(all))
            {
                // the norm: the last designation before the citation, „ISO 32000“ with its part behind it
                if (Norm.Matches(all[..match.Index]).LastOrDefault() is not { } norm) continue;
                var name = Regex.Match(all[norm.Index..], @"^ISO 32000-[12](?!\d)") is { Success: true } part ? part.Value : null;
                if (name is null || !held.TryGetValue(name, out var tables)) continue;
                cited++;
                var (clause, table) = (match.Groups["clause"].Value, int.Parse(match.Groups["table"].Value, System.Globalization.CultureInfo.InvariantCulture));
                var holds = tables.GetValueOrDefault(table) ?? "keinem Abschnitt";
                if (holds != clause && !holds.StartsWith(clause + ".", StringComparison.Ordinal))
                    faults.Add((starts.Where(s => s.At <= match.Index).Max(s => s.Line), match.Value, table, holds));
            }
        }
        return faults;
    }

    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, ".."));
}
