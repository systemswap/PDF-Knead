using System.Text.RegularExpressions;

namespace PdfKnead.Tests;

/// <summary>
/// Small rules of the format that have one place in the program: the walk through name and number trees, the flags of an annotation, the
/// way up along /Parent, the rights of an encrypted file, the writer of the files for the user — each test reads the sources of the
/// program and finds no second place — and the limits against oversized or crafted files, each of which has a name
/// (docs/normabgleich/AUFBAU.md, B4 to B6).
/// </summary>
public sealed class SharedRuleTests
{
    private static readonly Regex KeyDeclared = new(@"\b(\w+)\s*=\s*(?:[\w.]*\.)?PdfName\.(?:Get\(""(\w+)""\)|(F|Parent)\b)", RegexOptions.Compiled);

    /// <summary>
    /// Only <c>NameTree</c> and <c>NumberTree</c> read the pairs of a tree node (ISO 32000-2, 7.9.6, 7.9.7): no other source reads the array
    /// /Names or /Nums of a node. A walk of its own had its own limits for depth, nodes and loops — or lacked one
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1264, No. 1329). Named apart are the places that deal with one node as it is written, without
    /// walking: the split of a long list for PDF/A-1, the attachments a PDF/A part does not keep, the comparison of a parent tree node
    /// before and after an appended revision, and the pair an appended revision adds to the root of the parent tree.
    /// </summary>
    [Fact]
    public void Trees_AreWalkedOnlyByTheirBuildingBlocks()
    {
        string[] allowed =
        [
            "PdfKnead.Core/Pdf/Document/NameTree.cs", "PdfKnead.Core/Pdf/Document/NumberTree.cs", "PdfKnead.Core/Pdf/Document/TreeNodes.cs",
            "PdfKnead.Core/Pdf/Writing/PdfWriter.PdfA.cs", "PdfKnead.Core/Pdf/Signatures/RevisionChanges.cs",
            "PdfKnead.Core/Pdf/Writing/IncrementalStructure.cs",
        ];
        var faults = new List<string>();
        var files = 0;
        foreach (var (relative, lines) in Sources())
        {
            files++;
            if (allowed.Contains(relative)) continue;
            var keys = Keys(lines, "Names", "Nums");
            var read = new Regex(@"\.(?:GetArray\(\s*(?:" + keys + @")\s*\)|Get(?:Raw)?\(\s*(?:" + keys + @")\s*\)\)*\s*(?:is\s+PdfArray|as\s+PdfArray))");
            for (var i = 0; i < lines.Length; i++)
                if (read.IsMatch(Code(lines[i]))) faults.Add($"{relative}:{i + 1}: {lines[i].Trim()}");
        }
        Assert.True(files > 800, $"nur {files} Quelldateien gelesen");
        Assert.True(faults.Count == 0, "Paare eines Baumknotens außerhalb der Bausteine gelesen:\n" + string.Join("\n", faults));
    }

    /// <summary>
    /// The flags of an annotation (/F, ISO 32000-2, 12.5.3) are read and written as a number only by <c>AnnotationFlagSet</c>: elsewhere
    /// they are an <c>AnnotationFlags</c> value with named bits. Before, some twenty places tested bits by their numbers.
    /// </summary>
    [Fact]
    public void AnnotationFlags_AreANumberOnlyInTheirType()
    {
        var faults = new List<string>();
        foreach (var (relative, lines) in Sources())
        {
            if (relative == "PdfKnead.Core/Pdf/Document/AnnotationFlags.cs") continue;
            var keys = Keys(lines, "F");
            var number = new Regex(@"\.Get(?:Integer|Number)\(\s*(?:" + keys + @")\s*\)|\.Set\(\s*(?:" + keys + @")\s*,\s*(?:new\s+)?Pdf(?:Integer|Real)\b");
            for (var i = 0; i < lines.Length; i++)
                if (number.IsMatch(Code(lines[i]))) faults.Add($"{relative}:{i + 1}: {lines[i].Trim()}");
        }
        Assert.True(faults.Count == 0, "/F als Zahl außerhalb von AnnotationFlagSet:\n" + string.Join("\n", faults));
    }

    /// <summary>
    /// The way up along /Parent is walked by <c>ParentChain</c> only: no other source has a loop that goes from a dictionary to its
    /// /Parent — in its head, or in its body as a node replaced by its own parent. Before, some twenty places had one, with limits of 32, 64 or 128 levels. Named apart is the one loop that changes the fields
    /// above a widget taken out while writing (it reads and replaces each parent as an object of its source).
    /// </summary>
    [Fact]
    public void ParentChains_AreWalkedOnlyByTheResolver()
    {
        var faults = new List<string>();
        foreach (var (relative, lines) in Sources())
        {
            if (relative == "PdfKnead.Core/Pdf/Document/ParentChain.cs") continue;
            var keys = Keys(lines, "Parent");
            var step = new Regex(@"\.Get(?:Dictionary|Raw)?\(\s*(?:" + keys + @")\s*\)");
            // a node replaced by its own parent: the step of a loop written in its body
            var climb = new Regex(@"\b(\w+)\s*=\s*(?:\w+\(\s*)?\1\.Get(?:Dictionary|Raw)?\(\s*(?:" + keys + @")\s*\)");
            for (var i = 0; i < lines.Length; i++)
            {
                var code = Code(lines[i]);
                if (!(Regex.IsMatch(code, @"^\s*(?:for|while)\b") && step.IsMatch(code)) && !climb.IsMatch(code)) continue;
                if (relative == "PdfKnead.Core/Pdf/Writing/PdfWriter.cs" && code.Contains("child.GetRaw(PdfName.Parent) is PdfReference parentRef")) continue;
                faults.Add($"{relative}:{i + 1}: {lines[i].Trim()}");
            }
        }
        Assert.True(faults.Count == 0, "Schleife über /Parent außerhalb von ParentChain:\n" + string.Join("\n", faults));
    }

    private const string PermissionBit = @"PdfPermissions\.(?:Print|Modify|Copy|Annotate|FillForms|Accessibility|Assemble|PrintHighQuality)\b";

    // a single permission bit asked of a value: inside HasFlag(…), or masked with &
    private static readonly Regex BitAsked = new(
        @"HasFlag\([^)]*" + PermissionBit + @"|(?<!&)&\s*\(?\s*(?:[\w.]*\.)?" + PermissionBit + "|" + PermissionBit + @"\s*\)?\s*&(?!&)", RegexOptions.Compiled);

    // the rule of the revisions: a revision of the encryption compared with 2 or 3
    private static readonly Regex RevisionAsked = new(@"\bRevision\s*(?::\s*)?(?:>=|<=|<|>|==|!=)\s*[23]\b", RegexOptions.Compiled);

    /// <summary>
    /// What an encrypted file lets its user do is asked of <c>DocumentRights</c> only (ISO 32000-2, 7.6.4.2, Table 22): outside the folder
    /// of the encryption no source asks a value for a single permission bit, and none compares the revision of the encryption with 2 or
    /// 3 — the rule that bits 9 to 12 count from revision 3. Before, the interface asked the bits at five places, signing read them a
    /// second way and the notes on merging a third, without the rule of the revisions (docs/FEHLERGEDAECHTNIS.md, No. 1332). Named apart
    /// is the one place that deals with the value of /P itself, bit by bit: the window that edits it. The list „Berechtigungen“ was the
    /// second until it showed what the bits bring about (docs/FEHLERGEDAECHTNIS.md, No. 1342).
    /// </summary>
    [Fact]
    public void Rights_AreAskedOnlyOfDocumentRights()
    {
        var faults = new List<string>();
        foreach (var (relative, lines) in Sources())
        {
            if (relative.StartsWith("PdfKnead.Core/Pdf/Security/", StringComparison.Ordinal)) continue;
            // the window „Schutz“: one box per bit of the value it writes, filled from the value
            if (relative == "PdfKnead.Ui/Views/ProtectionWindow.axaml.cs") continue;
            for (var i = 0; i < lines.Length; i++)
            {
                var code = Code(lines[i]);
                if (RevisionAsked.IsMatch(code)) faults.Add($"{relative}:{i + 1}: {lines[i].Trim()}");
                if (BitAsked.IsMatch(code)) faults.Add($"{relative}:{i + 1}: {lines[i].Trim()}");
            }
        }
        Assert.True(faults.Count == 0, "Recht außerhalb von DocumentRights abgefragt:\n" + string.Join("\n", faults));
    }

    /// <summary>
    /// The gate of the writers (docs/normabgleich/AUFBAU.md, U9): what is written is one value — the writer of whole files keeps no version
    /// of its own beside its target —, the rule of the keys per version is reached only through the gate, and the incremental update
    /// passes every object it writes through it, at the one place it writes from.
    /// </summary>
    [Fact]
    public void WhatIsWritten_IsOneValue_AndItsRulesRunThroughTheGate()
    {
        var faults = new List<string>();
        var (passes, contexts) = (0, 0);
        foreach (var (relative, lines) in Sources())
            for (var i = 0; i < lines.Length; i++)
            {
                var code = Code(lines[i]);
                if (code.Contains("VersionKeys.Filter(", StringComparison.Ordinal) && relative != "PdfKnead.Core/Pdf/Writing/WriteGate.cs")
                    faults.Add($"{relative}:{i + 1}: die Schlüssel je Fassung am Tor vorbei: {lines[i].Trim()}");
                if (relative.StartsWith("PdfKnead.Core/Pdf/Writing/PdfWriter", StringComparison.Ordinal) && Regex.IsMatch(code, @"\bPdfVersion\??\s+_\w*[vV]ersion\b")
                    && !code.Contains("_contentVersion", StringComparison.Ordinal))
                    faults.Add($"{relative}:{i + 1}: eine Fassung neben dem Schreibziel: {lines[i].Trim()}");
                if (relative == "PdfKnead.Core/Pdf/Writing/IncrementalUpdate.cs")
                {
                    if (code.Contains("WriteGate.Pass(", StringComparison.Ordinal)) passes++;
                    if (code.Contains("PassTheGate();", StringComparison.Ordinal)) contexts++;
                }
            }
        Assert.True(faults.Count == 0, string.Join("\n", faults));
        Assert.Equal(1, passes);     // the chain over the new objects …
        Assert.Equal(1, contexts);   // … called where the update is written
    }

    // a file header written out: a string that begins a file, with its line end
    private static readonly Regex HeaderWritten = new(@"""%PDF-[^""]*\\n", RegexOptions.Compiled);

    // a producer of sheets or image pages called to write its file into a stream
    private static readonly Regex ProducerCalled = new(
        @"\bSheetPdf\.Write\(|\.WritePdf\(|\.WriteRasterPdf\(|\bnew RasterPdfBuilder\(|\bRasterExport\.Write\(", RegexOptions.Compiled);

    /// <summary>
    /// Every file for the user is written by the main writer: it chooses the version the content needs, applies the rules of writing and
    /// replaces the target safely. Only the main writer and three producers of intermediate files write a file header of their own — the
    /// sheets of a print job, pages as images, an empty document —, and these producers are called only where their result stays in
    /// memory and goes on through the main writer, or is spool data for the print service. Before, "save as PDF" of the print window wrote
    /// the sheets straight into the file of the user, with a fixed header (docs/normabgleich/AUFBAU.md, B4). The test sees who writes a
    /// header and who calls a producer; that a named place keeps the result in memory stands there and is read with it.
    /// </summary>
    [Fact]
    public void UserFiles_AreWrittenOnlyByTheMainWriter()
    {
        (string File, string Why)[] headers =
        [
            ("PdfKnead.Core/Pdf/Writing/PdfWriter.cs", "the main writer"),
            ("PdfKnead.Core/Printing/SheetPdf.cs", "the sheets of a print job: in memory for the file of the user, as spool data for the print service"),
            ("PdfKnead.Core/Pdf/Writing/RasterPdfBuilder.cs", "pages as images: an intermediate file in memory, or spool data"),
            ("PdfKnead.Core/Pdf/Editing/BlankPage.cs", "an empty document in memory, saved through the main writer"),
            ("PdfKnead.Cli/RedactionCases.cs", "crafted files for a check of the command line"),
            ("PdfKnead.Cli/LengthAttack.cs", "crafted files for a check of the command line"),
            ("PdfKnead.Cli/DocPiiCases.cs", "crafted files for a check of the command line"),
            ("PdfKnead.Cli/ImageTrapCases.cs", "crafted files for a check of the command line"),
        ];
        (string File, string Why)[] calls =
        [
            ("PdfKnead.Rendering/PrintSheets.cs", "the sheets as spool data (WritePdf, WriteRasterPdf); the file of the user goes through SheetPdf.Save"),
            ("PdfKnead.Core/Printing/CupsPrinting.cs", "spool data handed to the print service"),
            ("PdfKnead.Rendering/ScanPdf.cs", "scanned pages as a document in memory"),
            ("PdfKnead.Rendering/RasterExport.cs", "writes into the stream of its caller"),
            ("PdfKnead.Ui/ViewModels/DocumentViewModel.Pages.cs", "save as image: into memory, then the main writer"),
            ("PdfKnead.Ui/ViewModels/DocumentViewModel.Redaction.cs", "redacted pages as images: into memory, then the main writer"),
            ("PdfKnead.Cli/PrintCheck.cs", "the check of the printed sheets, and the sheets put down directly for the comparison of the two ways"),
            ("PdfKnead.Cli/SaveCheck.cs", "checks of saving as image, in memory"),
            ("PdfKnead.Cli/FormRecognitionCheck.cs", "a scanned form as a test case in memory"),
        ];
        var faults = new List<string>();
        var used = new HashSet<string>();
        foreach (var (relative, lines) in Sources())
            for (var i = 0; i < lines.Length; i++)
            {
                var code = Code(lines[i]);
                if (HeaderWritten.IsMatch(code))
                {
                    if (headers.Any(h => h.File == relative)) used.Add("h:" + relative);
                    else faults.Add($"{relative}:{i + 1}: schreibt einen Dateikopf: {lines[i].Trim()}");
                }
                if (ProducerCalled.IsMatch(code))
                {
                    if (calls.Any(c => c.File == relative)) used.Add("c:" + relative);
                    else faults.Add($"{relative}:{i + 1}: ruft einen Erzeuger von Zwischendateien: {lines[i].Trim()}");
                }
            }
        faults.AddRange(headers.Where(h => !used.Contains("h:" + h.File)).Select(h => $"Ausnahme ohne Stelle (Dateikopf): {h.File}"));
        faults.AddRange(calls.Where(c => !used.Contains("c:" + c.File)).Select(c => $"Ausnahme ohne Stelle (Erzeuger): {c.File}"));
        Assert.True(faults.Count == 0, "Datei am Hauptschreiber vorbei:\n" + string.Join("\n", faults));
    }

    // a counter, a set of visited things or a depth compared with a number
    private static readonly Regex WideLimit = new(
        @"\b(depth|level|levels|guard|hops|steps|budget|count|seen\.Count|visited\.Count|i|n|k|nodes|visits)\b\s*(?:\+\+|--)?\s*(<=|>=|<|>)\s*(\d[\d_]+)\b",
        RegexOptions.Compiled);

    private static readonly Regex DeepLimit = new(@"\b(depth|level|levels|guard|hops)\b\s*(<=|>=|<|>)\s*(\d+)\b", RegexOptions.Compiled);

    /// <summary>
    /// A limit against oversized or crafted files has a name: no source compares a counter with a bare number of 1000 or more, or a depth
    /// with one of 4 or more. The same thing limited at several places is a constant of <c>PdfLimits</c>; a thing limited in one type is a
    /// constant there, and where a type takes another number than <c>PdfLimits</c> for the same thing its name ends in <c>Here</c>. Before,
    /// 238 such numbers stood in 95 files — 55 times 10 000 for the entries of some list —, and a reader could not tell what a number
    /// bounded or whether the same thing had the same bound elsewhere. Named apart are the numbers that are no such limit but a number of a
    /// format or the size of a table of the program.
    /// </summary>
    [Fact]
    public void Limits_HaveNames()
    {
        (string File, string Comparison, string Why)[] format =
        [
            ("PdfKnead.Core/Fonts/CffFont.cs", "count<1240", "the bias of a subroutine number by the count of subroutines, a formula of the format"),
            ("PdfKnead.Core/Fonts/CffFont.cs", "count<33900", "the same formula"),
            ("PdfKnead.Core/Fonts/OpenTypeFont.cs", "count>65536", "point numbers of a glyph are 16 bits wide"),
            ("PdfKnead.Core/Imaging/Lanczos.cs", "i<4096", "the size of a table of the program"),
            ("PdfKnead.Core/Pdf/Accessibility/StandardStructure.cs", "level<=6", "the six heading levels H1 to H6 of the standard structure types"),
            ("PdfKnead.Core/Pdf/Filters/Jpx/JpxProfile.cs", "levels>32", "the most decomposition levels a codestream may name"),
            ("PdfKnead.Core/Pdf/Graphics/ColorSpace.Managed.cs", "i<=4096", "the size of a table of the program"),
            ("PdfKnead.Core/Pdf/Graphics/PdfFunction.cs", "depth>256", "the nesting of braces the format allows writers of a calculator function"),
        ];
        var faults = new List<string>();
        var met = new HashSet<(string, string)>();
        foreach (var (relative, lines) in Sources())
            for (var i = 0; i < lines.Length; i++)
                foreach (var comparison in BareLimits(Code(lines[i])))
                {
                    if (format.Any(f => f.File == relative && f.Comparison == comparison))
                    {
                        met.Add((relative, comparison));
                        continue;
                    }
                    faults.Add($"{relative}:{i + 1}: {comparison}: {lines[i].Trim()}");
                }
        Assert.True(faults.Count == 0, "Grenze ohne Namen (gemeinsam: PdfLimits; sonst eine Konstante des Typs):\n" + string.Join("\n", faults));
        var unused = format.Where(f => !met.Contains((f.File, f.Comparison))).Select(f => $"{f.File}: {f.Comparison}").ToList();
        Assert.True(unused.Count == 0, "Ausnahme ohne Stelle:\n" + string.Join("\n", unused));
    }

    /// <summary>The comparisons of a line of code that are a limit written as a bare number, each as variable, operator and number without spaces.</summary>
    private static List<string> BareLimits(string code)
    {
        var found = new SortedDictionary<int, string>();
        foreach (var pattern in new[] { WideLimit, DeepLimit })
            foreach (Match m in pattern.Matches(code))
            {
                var value = long.Parse(m.Groups[3].Value.Replace("_", ""), System.Globalization.CultureInfo.InvariantCulture);
                var depth = m.Groups[1].Value is "depth" or "level" or "levels" or "guard" or "hops";
                if (depth && value >= 4 || value >= 1000) found[m.Groups[1].Index] = m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value;
            }
        return [.. found.Values];
    }

    /// <summary>The patterns on examples: what counts, and what does not.</summary>
    [Fact]
    public void Patterns_OnExamples()
    {
        string[] lines = ["private static readonly PdfName Pairs = PdfName.Get(\"Nums\"), Flag = PdfName.Get(\"F\"), Up = PdfName.Parent;"];
        Assert.Equal(@"(?:[\w.]*\.)?PdfName\.Get\(""Nums""\)|\bPairs\b", Keys(lines, "Nums"));
        Assert.Contains(@"\bFlag\b", Keys(lines, "F"));
        Assert.Contains(@"\bUp\b", Keys(lines, "Parent"));
        Assert.Equal("var a = b;   ", Code("var a = b;   // GetArray(Names)"));
        Assert.Equal("var s = \"//\"; ", Code("var s = \"//\"; // x"));
        Assert.Matches(BitAsked, "if (s.Permissions.HasFlag(Core.Pdf.Security.PdfPermissions.Copy)) return;");
        Assert.Matches(BitAsked, "var fill = (p & PdfPermissions.FillForms) != 0;");
        Assert.Matches(BitAsked, "var fill = (PdfPermissions.FillForms & p) != 0;");
        Assert.DoesNotMatch(BitAsked, "var p = PdfPermissions.Print | PdfPermissions.Copy; var all = (p & PdfPermissions.All) == PdfPermissions.All;");
        Assert.DoesNotMatch(BitAsked, "if (rights.Copy && PdfPermissions.Copy == bit) return;");
        Assert.Matches(RevisionAsked, "if (security is { Revision: >= 3 } s) return;");
        Assert.Matches(RevisionAsked, "var old = s.Revision < 3;");
        Assert.DoesNotMatch(RevisionAsked, "if (Revision >= 5) return;");
        Assert.Matches(HeaderWritten, "Write(\"%PDF-1.7\\n\"u8);");
        Assert.Matches(HeaderWritten, "var text = new StringBuilder($\"%PDF-{version}\\n\");");
        Assert.DoesNotMatch(HeaderWritten, "if (head.AsSpan().StartsWith(\"%PDF-2.\"u8)) return;");
        Assert.Matches(ProducerCalled, "sheets.WritePdf(all, file, cancel);");
        Assert.Matches(ProducerCalled, "SheetPdf.Write(pages, sheets, null, output);");
        Assert.Matches(ProducerCalled, "var builder = new RasterPdfBuilder(output);");
        Assert.DoesNotMatch(ProducerCalled, "public void WritePdf(IReadOnlyList<int> sheets, Stream output, CancellationToken cancel)");
        Assert.DoesNotMatch(ProducerCalled, "var result = await doc.WritePdfAAsync(part, null); sheets.SavePdf(all, path, cancel);");
        Assert.Equal(["i<10_000"], BareLimits("for (var i = 0; i < annots.Count && i < 10_000; i++)"));
        Assert.Equal(["depth>8", "seen.Count>=100_000"], BareLimits("if (depth > 8 || seen.Count >= 100_000) return;"));
        Assert.Equal(["depth<32"], BareLimits("while (node is not null && depth++ < 32)"));
        Assert.Empty(BareLimits("if (depth > PdfLimits.MaxFormNesting || i < MaxEntries || depth < 3 || i < 256 || length > 100_000) return;"));
    }

    /// <summary>The ways a file names one of the keys: <c>PdfName.Get("…")</c>, <c>PdfName.F</c> or <c>PdfName.Parent</c>, and the fields it declares for them.</summary>
    private static string Keys(string[] lines, params string[] keys)
    {
        var names = new List<string>();
        foreach (var key in keys)
        {
            names.Add(@"(?:[\w.]*\.)?PdfName\.Get\(""" + key + @"""\)");
            if (key is "F" or "Parent") names.Add(@"(?:[\w.]*\.)?PdfName\." + key + @"\b");
        }
        foreach (var line in lines)
            foreach (Match m in KeyDeclared.Matches(line))
                if (keys.Contains(m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value)) names.Add(@"\b" + Regex.Escape(m.Groups[1].Value) + @"\b");
        return string.Join("|", names.Distinct());
    }

    /// <summary>The line without its line comment (a <c>//</c> inside a string literal stays).</summary>
    private static string Code(string line)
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
            else if (!inString && c == '/' && line[i + 1] == '/') return line[..i];
        }
        return line;
    }

    /// <summary>The source files of the program: every project folder that is not a test project.</summary>
    private static IEnumerable<(string Relative, string[] Lines)> Sources()
    {
        var root = Root();
        foreach (var project in Directory.EnumerateDirectories(root)
                     .Where(folder => !Path.GetFileName(folder).EndsWith(".Tests", StringComparison.Ordinal) && Directory.EnumerateFiles(folder, "*.csproj").Any())
                     .Order(StringComparer.Ordinal))
            foreach (var file in Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Contains("/obj/") || relative.Contains("/bin/")) continue;
                yield return (relative, File.ReadAllLines(file));
            }
    }

    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, ".."));
}
