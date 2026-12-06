using System.Text.RegularExpressions;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// The version of the format as a type of its own (<see cref="PdfVersion"/>; ISO 32000-2, 7.5.2 and Annex I.2): what it reads, how it
/// orders, and that the core compares versions nowhere else.
/// </summary>
public sealed class PdfVersionTests
{
    /// <summary>A version is major and minor, digits only; the text stays as it was read, also where it is no version.</summary>
    [Theory]
    [InlineData("1.7", true, 1, 7)]
    [InlineData("2.0", true, 2, 0)]
    [InlineData("1.10", true, 1, 10)]
    [InlineData("10.0", true, 10, 0)]
    [InlineData("2", false, 0, 0)]
    [InlineData("1.7a", false, 0, 0)]
    [InlineData(".7", false, 0, 0)]
    [InlineData("1.-7", false, 0, 0)]
    [InlineData("zwei", false, 0, 0)]
    [InlineData("", false, 0, 0)]
    public void Reads_MajorAndMinor_AndKeepsTheText(string text, bool isVersion, int major, int minor)
    {
        Assert.Equal(isVersion, PdfVersion.TryParse(text, out var version));
        Assert.Equal(isVersion, version.IsVersion);
        Assert.Equal((major, minor), (version.Major, version.Minor));
        Assert.Equal(text, version.Text);
        Assert.Equal(text, version.ToString());
    }

    /// <summary>
    /// Order: versions as pairs of integers; a text that is no version as a number where both sides are numbers, else ordinally — the order a
    /// damaged /Version has always had when the newest of header and catalogue is sought.
    /// </summary>
    [Theory]
    [InlineData("1.9", "1.10", -1)]
    [InlineData("2.0", "1.10", 1)]
    [InlineData("1.7", "1.7", 0)]
    [InlineData("2", "1.7", 1)]
    [InlineData("2", "2.0", 0)]
    [InlineData("1.75", "1.8", 1)]
    [InlineData("zwei", "1.7", 1)]
    [InlineData("abc", "abd", -1)]
    [InlineData("", "1.0", -1)]
    public void Orders_ByParts_ThenAsNumber_ThenOrdinally(string a, string b, int sign)
    {
        var (x, y) = (new PdfVersion(a), new PdfVersion(b));
        Assert.Equal(sign, Math.Sign(x.CompareTo(y)));
        Assert.Equal(-sign, Math.Sign(y.CompareTo(x)));
        Assert.Equal(sign < 0, x < y);
        Assert.Equal(sign <= 0, x <= y);
        Assert.Equal(sign > 0, x > y);
        Assert.Equal(sign >= 0, x >= y);
        Assert.Equal(sign == 0, x == y);
        Assert.Equal(sign != 0, x != y);
        if (sign == 0) Assert.Equal(x.GetHashCode(), y.GetHashCode());
        Assert.Equal(sign < 0 ? y : x, PdfVersion.Max(x, y));
    }

    /// <summary>The named versions are what their names say, and an unset value is an empty text below every version.</summary>
    [Fact]
    public void NamedVersions_AndTheUnsetValue()
    {
        Assert.Equal("1.4", PdfVersion.V14.Text);
        Assert.Equal("2.0", PdfVersion.V20.Text);
        Assert.True(PdfVersion.V17 < PdfVersion.V20 && PdfVersion.V10 < PdfVersion.V11 && PdfVersion.V16 > PdfVersion.V15);
        Assert.Equal("", default(PdfVersion).Text);
        Assert.False(default(PdfVersion).IsVersion);
        Assert.True(default(PdfVersion) < PdfVersion.V10);
        Assert.True(new PdfVersion("1.70").IsNumber && new PdfVersion("2").IsNumber && !new PdfVersion("zwei").IsNumber);
    }

    /// <summary>
    /// What a file is written in: the requested version where the writer offers it, named exactly so — anything else, also a text that
    /// only equals an offered version as a number, becomes 1.7 and never reaches a header.
    /// </summary>
    [Theory]
    [InlineData("1.4", "1.4")]
    [InlineData("2.0", "2.0")]
    [InlineData("1.3", "1.7")]
    [InlineData("2", "1.7")]
    [InlineData("1.07", "1.7")]
    [InlineData("2.1", "1.7")]
    [InlineData("zwei", "1.7")]
    public void Selectable_OnlyTheOfferedVersionsNamedExactly(string requested, string written)
    {
        Assert.Equal(written, PdfWriter.Selectable(requested).Text);
        using var doc = Core.Pdf.Editing.BlankPage.CreateDocument(595.28, 841.89, 1);
        using var output = new MemoryStream();
        var result = PdfWriter.Write(doc, output, new PdfSaveOptions { Version = requested });
        Assert.Equal(written, result.Version.Text);
        Assert.StartsWith($"%PDF-{written}\n", System.Text.Encoding.Latin1.GetString(output.ToArray(), 0, 16));
    }

    /// <summary>
    /// The measure of the restructuring (docs/normabgleich/AUFBAU.md, U1): the core compares versions through the type only — no comparison
    /// of a version as text, as a decimal fraction or through a helper of the writer is left outside <c>PdfVersion.cs</c>.
    /// </summary>
    [Fact]
    public void Core_ComparesVersionsOnlyThroughTheType()
    {
        var core = Path.Combine(Root(), "PdfKnead.Core");
        var forbidden = new Regex(
            @"CompareVersions\s*\(|VersionParts\s*\(|string\.Compare(Ordinal)?\s*\(\s*\w*[Vv]ersion\w*\s*,|" +
            @"string\.Compare(Ordinal)?\s*\([^;]*""[12]\.\d""|double\.(Try)?Parse\s*\(\s*\w*[Vv]ersion\b");
        var faults = new List<string>();
        foreach (var file in Directory.EnumerateFiles(core, "*.cs", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(file) == "PdfVersion.cs" || file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
            var number = 0;
            foreach (var line in File.ReadLines(file))
            {
                number++;
                if (forbidden.IsMatch(line)) faults.Add($"{Path.GetRelativePath(core, file)}:{number}: {line.Trim()}");
            }
        }
        Assert.True(faults.Count == 0, "Vergleich einer Fassung über Text im Kern:\n" + string.Join("\n", faults));
    }

    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", ".."));
}
