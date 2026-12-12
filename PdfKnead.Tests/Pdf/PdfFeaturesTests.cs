using System.Text.RegularExpressions;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// The table of what hangs on the version of PDF (<see cref="PdfFeatures"/>; docs/normabgleich/AUFBAU.md, U8): what its questions answer,
/// that every row is whole, and that the sources ask the table instead of comparing a version with a fixed one themselves.
/// </summary>
public sealed class PdfFeaturesTests
{
    /// <summary>A feature is there from its first version on; one without a first version from the start.</summary>
    [Theory]
    [InlineData(PdfFeature.ObjectStreams, "1.4", false)]
    [InlineData(PdfFeature.ObjectStreams, "1.5", true)]
    [InlineData(PdfFeature.ObjectStreams, "2.0", true)]
    [InlineData(PdfFeature.VisibilityExpressions, "1.5", false)]
    [InlineData(PdfFeature.VisibilityExpressions, "1.6", true)]
    [InlineData(PdfFeature.FileSpecificationUnicodeName, "1.6", false)]
    [InlineData(PdfFeature.FileSpecificationUnicodeName, "1.7", true)]
    [InlineData(PdfFeature.StructureNamespaces, "1.7", false)]
    [InlineData(PdfFeature.StructureNamespaces, "2.0", true)]
    [InlineData(PdfFeature.ProcSet, "1.0", true)]
    [InlineData(PdfFeature.ProcSet, "2.0", true)]
    public void Has_FromTheFirstVersionOn(PdfFeature feature, string version, bool expected) =>
        Assert.Equal(expected, PdfFeatures.Has(feature, version));

    /// <summary>What a version takes away is gone from that version on; what it deprecates is still there and counts as left behind.</summary>
    [Fact]
    public void RemovedIsGone_DeprecatedStaysAndIsOutdated()
    {
        Assert.True(PdfFeatures.Has(PdfFeature.CalCmyk, PdfVersion.V17));
        Assert.False(PdfFeatures.Has(PdfFeature.CalCmyk, PdfVersion.V20));
        Assert.False(PdfFeatures.Has(PdfFeature.CalCmyk, PdfVersion.V10));
        Assert.True(PdfFeatures.Outdated(PdfFeature.CalCmyk, PdfVersion.V20));
        Assert.False(PdfFeatures.Outdated(PdfFeature.CalCmyk, PdfVersion.V17));

        Assert.True(PdfFeatures.Has(PdfFeature.TransferFunctions, PdfVersion.V20));
        Assert.True(PdfFeatures.Outdated(PdfFeature.TransferFunctions, PdfVersion.V20));
        Assert.False(PdfFeatures.Outdated(PdfFeature.TransferFunctions, PdfVersion.V17));
        Assert.False(PdfFeatures.Outdated(PdfFeature.ObjectStreams, PdfVersion.V20));
    }

    /// <summary>The first version of a feature is the one the writer raises a file to; a feature without one has none to give.</summary>
    [Fact]
    public void Since_GivesTheFirstVersion()
    {
        Assert.Equal(PdfVersion.V15, PdfFeatures.Since(PdfFeature.Jpeg2000));
        Assert.Equal(PdfVersion.V16, PdfFeatures.Since(PdfFeature.OpenTypeFontFiles));
        Assert.Equal(PdfVersion.V20, PdfFeatures.Since(PdfFeature.EncryptionAesGcm));
        Assert.Throws<InvalidOperationException>(() => PdfFeatures.Since(PdfFeature.ProcSet));
    }

    /// <summary>
    /// Every feature has its row; a row names the place in the norm as the tools name it (rule set, clause, and where there is one the
    /// table and its key), and its versions follow one another: first version, then the one that deprecates, then the one that removes.
    /// </summary>
    [Fact]
    public void EveryRowIsWhole()
    {
        var place = new Regex(@"^[a-z][a-z0-9-]* [A-Z0-9][A-Za-z0-9.]*(, Tabelle [A-Z0-9.]+(, [A-Za-z0-9_]+)?)?$");
        var rows = PdfFeatures.Rows().ToList();
        Assert.Equal(Enum.GetValues<PdfFeature>().Length, rows.Count);
        var faults = new List<string>();
        foreach (var (feature, since, deprecated, removed, norm) in rows)
        {
            if (!place.IsMatch(norm)) faults.Add($"{feature}: Normstelle „{norm}“ nicht in der festen Form");
            if (since is null && deprecated is null && removed is null) faults.Add($"{feature}: keine Fassung genannt");
            if (since is { } s && deprecated is { } d && d <= s) faults.Add($"{feature}: veraltet ({d}) nicht nach ab ({s})");
            if ((deprecated ?? since) is { } before && removed is { } r && r <= before) faults.Add($"{feature}: entfallen ({r}) nicht nach {before}");
        }
        Assert.True(faults.Count == 0, string.Join("\n", faults));
    }

    /// <summary>The limits of a version, and the version a part of PDF/A takes them from.</summary>
    [Fact]
    public void Limits_AreThoseOfTheVersionAPartBuildsOn()
    {
        Assert.Equal(new PdfVersionLimits(32767, 65535, 8, 2, 8191), PdfFeatures.LimitsOf(PdfVersion.V14));
        Assert.Equal(new PdfVersionLimits(3.403e38, 32767, 32, 4, int.MaxValue), PdfFeatures.LimitsOf(PdfVersion.V17));
        Assert.Equal(PdfFeatures.LimitsOf(PdfVersion.V17), PdfFeatures.LimitsOf(PdfVersion.V20));
        Assert.Equal(PdfVersion.V14, PdfAConformance.A1b.BaseVersion());
        Assert.Equal(PdfVersion.V17, PdfAConformance.A2u.BaseVersion());
        Assert.Equal(PdfVersion.V17, PdfAConformance.A3a.BaseVersion());
        Assert.Equal(PdfVersion.V20, PdfAConformance.A4f.BaseVersion());
        Assert.Equal(PdfFeatures.LimitsOf(PdfVersion.V14), PdfAConformance.A1a.Limits());
        Assert.Equal(PdfFeatures.LimitsOf(PdfVersion.V17), PdfAConformance.A4.Limits());
        Assert.Equal(PdfFeatures.LimitsOf(PdfVersion.V17), PdfAConformance.None.Limits());
    }

    /// <summary>
    /// Places that compare the version of a file with a fixed version without asking what the format has — arithmetic on versions and
    /// rules of a profile, each with its reason. Anything else asks <see cref="PdfFeatures"/>.
    /// </summary>
    private static readonly (string File, string Line, string Reason)[] Exceptions =
    [
        ("PdfKnead.Core/Pdf/Document/PdfDocument.cs", "NewerThanKnown(PdfVersion version) =>", "Rechnen: neuer als die neueste Fassung, die das Programm kennt"),
        ("PdfKnead.Core/Pdf/Writing/PdfWriter.cs", "MergeVersion(IEnumerable<PdfVersion> versions) =>", "Rechnen: die Fassung einer zusammengeführten Datei"),
        ("PdfKnead.Core/Pdf/Writing/PdfWriter.cs", "if (_target.Version >= PdfVersion.V20 || _pdfA is not null || version <=", "Rechnen: über der neuesten Fassung wird nichts verlangt"),
        ("PdfKnead.Core/Pdf/Writing/PdfWriter.cs", ": part == 1 && _target.Version > PdfVersion.V14 ||", "Regel des Profils: die Fassungen, die ein Teil von PDF/A zulässt (U10)"),
        ("PdfKnead.Core/Pdf/Writing/PdfWriter.cs", "if (part >= 2 && _target.Version < PdfVersion.V20) Break(", "Regel des Profils: PDF/UA-2 setzt PDF 2.0 voraus (U10)"),
        ("PdfKnead.Core/Pdf/Writing/PdfWriter.cs", "if (part == 1 && _target.Version >= PdfVersion.V20) Break(", "Regel des Profils: PDF/UA-1 erlaubt höchstens PDF 1.7 (U10)"),
        ("PdfKnead.Core/Pdf/Accessibility/AccessibilityCheck.cs", "var twoZero = doc.Version >= PdfVersion.V20;", "Regel des Profils: welcher Teil von PDF/UA zur Fassung gehört (U10)"),
        ("PdfKnead.Core/Pdf/Accessibility/AccessibilityCheck.Document.cs", "else if (doc.Version < PdfVersion.V20)", "Regel des Profils: PDF/UA-2 verlangt PDF 2.0 (U10)"),
        ("PdfKnead.Core/Pdf/Writing/PdfWriter.cs", "return version < PdfVersion.V14 ? PdfVersion.V14 : PdfVersion.V20;", "Rechnen: die Fassung, in der eine Datei einer Fassung geschrieben wird"),
        ("PdfKnead.Ui/ViewModels/MainViewModel.cs", "SelectedVersion = doc.NewestSourceVersion >=", "Rechnen: die Fassung, die „Speichern unter“ vorschlägt"),
    ];

    /// <summary>
    /// The measure of the restructuring (docs/normabgleich/AUFBAU.md, U8): no source of the program compares a version with a fixed
    /// version, and none keeps a flag for one, outside the table — but for the places named above, each of which the sources still hold.
    /// </summary>
    [Fact]
    public void Sources_AskTheTableWhatAVersionHas()
    {
        var root = Root();
        var fixedVersion = @"(?:\w+\.)*PdfVersion\.V\d+\b";
        var comparison = @"(?:<=|>=|==|!=|(?<![=\-<>])<(?![=<])|(?<![=\-<>])>(?![=>]))";
        var forbidden = new Regex(
            $@"{comparison}\s*{fixedVersion}|{fixedVersion}\s*{comparison}|\bis\s+(?:not\s+)?{fixedVersion}|\.CompareTo\(\s*{fixedVersion}|" +
            @"\bbool\s+(?:[Pp]df(?:1[0-7]|20)|below\d+)\b|\bvar\s+(?:pdf(?:1[0-7]|20)|below\d+)\s*=");
        var used = new bool[Exceptions.Length];
        var faults = new List<string>();
        var projects = new List<string> { "PdfKnead.Core", "PdfKnead.Rendering", "PdfKnead.Ui", "PdfKnead.Cli", "PdfKnead.Desktop" };
        projects.Add("PdfKnead.EInvoice");   // Andockstelle E-Rechnung (KONZEPT §5.24)
        foreach (var project in projects)
        {
            var folder = Path.Combine(root, project);
            if (!Directory.Exists(folder)) continue;
            foreach (var file in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
            {
                var name = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (name is "PdfKnead.Core/Pdf/PdfFeatures.cs" or "PdfKnead.Core/Pdf/PdfVersion.cs" || name.Contains("/obj/") || name.Contains("/bin/")) continue;
                var number = 0;
                foreach (var line in File.ReadLines(file))
                {
                    number++;
                    var code = line.TrimStart();
                    if (code.StartsWith("//", StringComparison.Ordinal) || !forbidden.IsMatch(line)) continue;
                    var at = Array.FindIndex(Exceptions, e => e.File == name && line.Contains(e.Line, StringComparison.Ordinal));
                    if (at >= 0) used[at] = true;
                    else faults.Add($"{name}:{number}: {code}");
                }
            }
        }
        for (var i = 0; i < Exceptions.Length; i++)
            if (!used[i]) faults.Add($"Ausnahme ohne Stelle: {Exceptions[i].File} „{Exceptions[i].Line}“");
        Assert.True(faults.Count == 0, "Vergleich einer Fassung mit einer festen Fassung außerhalb der Tabelle der Merkmale:\n" + string.Join("\n", faults));
    }

    /// <summary>What the measure takes for a comparison, and what it leaves alone.</summary>
    [Theory]
    [InlineData("if (_version >= PdfVersion.V15) x();", true)]
    [InlineData("var a = version < Core.Pdf.PdfVersion.V20;", true)]
    [InlineData("return PdfVersion.V17 == doc.Version;", true)]
    [InlineData("private bool Pdf20 => Has(PdfFeature.StructureNamespaces);", true)]
    [InlineData("var below15 = !Has(PdfFeature.ObjectStreams);", true)]
    [InlineData("1 => PdfVersion.V14,", false)]
    [InlineData("version = PdfVersion.V17;", false)]
    [InlineData("public PdfVersion Version { get; init; } = PdfVersion.V17;", false)]
    [InlineData("Aggregate(PdfVersion.V10, PdfVersion.Max);", false)]
    [InlineData("public bool Pdf20Types => _pdf20Namespace is not null;", false)]
    [InlineData("if (space == StructureSpace.Pdf20) return;", false)]
    public void Measure_KnowsAComparison(string line, bool comparison)
    {
        var fixedVersion = @"(?:\w+\.)*PdfVersion\.V\d+\b";
        var op = @"(?:<=|>=|==|!=|(?<![=\-<>])<(?![=<])|(?<![=\-<>])>(?![=>]))";
        var forbidden = new Regex(
            $@"{op}\s*{fixedVersion}|{fixedVersion}\s*{op}|\bis\s+(?:not\s+)?{fixedVersion}|\.CompareTo\(\s*{fixedVersion}|" +
            @"\bbool\s+(?:[Pp]df(?:1[0-7]|20)|below\d+)\b|\bvar\s+(?:pdf(?:1[0-7]|20)|below\d+)\s*=");
        Assert.Equal(comparison, forbidden.IsMatch(line));
    }

    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", ".."));
}
