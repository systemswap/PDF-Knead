using System.Text;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Signatures;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Core.Platform;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// The gate of the writers (docs/normabgleich/AUFBAU.md, U9): the rules that shape an object because of the version written run as one
/// chain over one context, for a file written anew and for an incremental update — the update against the version of the file it is
/// appended to, over the objects it adds (docs/FEHLERGEDAECHTNIS.md, No. 1340).
/// </summary>
public sealed class WriteGateTests
{
    private static readonly Lazy<SigningCertificate> Own = new(() =>
        SigningCertificates.CreateOwn("Max Mustermann", Path.Combine(Path.GetTempPath(), "pdf-knead-tests", $"tor-{Guid.NewGuid():N}.p12")));

    private static readonly DateTimeOffset When = new(2026, 12, 12, 10, 0, 0, TimeSpan.FromHours(1));

    private static InkElement Signature() => new()
    {
        Rect = new PdfRectangle(350, 100, 530, 160),
        Strokes = [[0, 20, 40, 50, 90, 10, 140, 45, 175, 25]],
        StrokeWidth = 3,
        Color = 0x1B3A8C,
        Digital = new DigitalSigning("Max Mustermann · 12.12.2026 10:00"),
    };

    /// <summary>An empty page written as a version.</summary>
    private static byte[] Blank(string version)
    {
        using var blank = BlankPage.CreateDocument(595, 842, 1);
        using var written = new MemoryStream();
        PdfWriter.Write(blank, PageItem.From(blank), written, new PdfSaveOptions { Version = version, ObjectStreams = false });
        return written.ToArray();
    }

    private static byte[] Appended(byte[] original, Action<PdfDocument, IncrementalUpdate> change)
    {
        using var doc = PdfDocument.Open(original);
        var update = new IncrementalUpdate(doc);
        change(doc, update);
        using var output = new MemoryStream();
        update.WriteTo(output);
        return output.ToArray();
    }

    private static string Latin(byte[] bytes, int from = 0) => Encoding.Latin1.GetString(bytes, from, bytes.Length - from);

    /// <summary>The value a rule hands to the context, and the context of a version.</summary>
    private static (GateContext Context, List<PdfVersion> Needed) Context(string version, PdfAConformance profile = PdfAConformance.None)
    {
        var needed = new List<PdfVersion>();
        return (new GateContext(new WriteTarget(version, profile), (v, _) => needed.Add(v)), needed);
    }

    [Fact]
    public void Target_AnswersForItsVersion_AndAnUpdateHasThatOfItsFile()
    {
        var target = new WriteTarget(PdfVersion.V14);
        Assert.False(target.IsPdfA);
        Assert.False(target.Has(PdfFeature.ObjectStreams));
        Assert.True(target.In(PdfVersion.V15).Has(PdfFeature.ObjectStreams));
        Assert.True(new WriteTarget(PdfVersion.V20).Outdated(PdfFeature.ProcSet));
        var archive = new WriteTarget(PdfVersion.V17, PdfAConformance.A2b);
        Assert.True(archive.IsPdfA);
        Assert.Equal(PdfAConformance.A2b, archive.In(PdfVersion.V14).Profile);

        using var doc = PdfDocument.Open(Blank("1.5"));
        Assert.Equal(new WriteTarget(PdfVersion.V15), WriteTarget.OfFile(doc));
    }

    /// <summary>The chain names its rules in their order; a rule that has nothing to say gives back the object it got.</summary>
    [Fact]
    public void Chain_HasItsRulesInOrder_AndLeavesAloneWhatFits()
    {
        Assert.Equal(["keys of the version", "what a stream needs", "declared extensions"], WriteGate.Rules.Select(r => r.Name));
        var (context, needed) = Context("1.7");
        var page = TestPdf.Dict(("Type", TestPdf.N("Page")), ("Tabs", TestPdf.N("R")));
        Assert.Same(page, WriteGate.Pass(page, context));
        Assert.Empty(needed);
    }

    [Fact]
    public void Chain_KeysGo_AStreamAndADeclarationSayWhatTheyNeed()
    {
        var (context, needed) = Context("1.4");
        // the key of a later version goes (rule 1) …
        var page = TestPdf.Dict(("Type", TestPdf.N("Page")), ("Tabs", TestPdf.N("R")));
        Assert.False(Assert.IsType<PdfDictionary>(WriteGate.Pass(page, context)).ContainsKey(PdfName.Get("Tabs")));
        Assert.Empty(needed);
        // … a stream names what its data need (rule 2) …
        var image = new PdfStream(TestPdf.Dict(("Type", TestPdf.N("XObject")), ("Subtype", TestPdf.N("Image")), ("Filter", TestPdf.N("JPXDecode"))), [0]);
        Assert.Same(image, WriteGate.Pass(image, context));
        Assert.Equal([PdfVersion.V15], needed);
        // … and a catalogue the base version of what it declares (rule 3)
        needed.Clear();
        var catalog = TestPdf.Dict(("Type", TestPdf.N("Catalog")),
            ("Extensions", TestPdf.Dict(("ESIC", TestPdf.Dict(("BaseVersion", TestPdf.N("1.7")), ("ExtensionLevel", PdfInteger.Of(2)))))));
        Assert.Same(catalog, WriteGate.Pass(catalog, context));
        Assert.Equal([PdfVersion.V17], needed);
        // PDF/A has a fixed version: its conversion decides, the two rules that only name a need stay silent
        var (archive, none) = Context("1.4", PdfAConformance.A1b);
        WriteGate.Pass(image, archive);
        WriteGate.Pass(catalog, archive);
        Assert.Empty(none);
    }

    /// <summary>
    /// The condition of the restructuring: a rule of the chain runs when an update is appended. A PAdES signature declares its extension
    /// with base version 1.7 (ETSI EN 319 142-1); in a file below 1.7 the base version must not lie above the version of the file (ISO
    /// 32000-2, 7.12.4, sentence 2) — the update raises the version in its catalogue. Before, the declaration stood in a file that still
    /// called itself 1.4 (docs/FEHLERGEDAECHTNIS.md, No. 1340).
    /// </summary>
    [Theory]
    [InlineData("1.4")]
    [InlineData("1.6")]
    public void Append_ADeclarationAboveTheVersionOfTheFile_RaisesItInTheCatalogue(string version)
    {
        var file = Blank(version);
        byte[] signed;
        using (var doc = PdfDocument.Open(file))
            signed = PdfSigner.Sign(doc, 0, Signature(), Own.Value, When);
        Assert.Equal(file, signed.AsSpan(0, file.Length).ToArray());   // the header stays: only the update speaks

        using var reopened = PdfDocument.Open(signed);
        Assert.Equal(version, reopened.HeaderVersion.Text);
        var declared = reopened.Catalog!.GetDictionary(PdfName.Get("Extensions"))!.GetDictionary(PdfName.Get("ESIC"))!;
        Assert.Equal("1.7", declared.GetName(PdfName.Get("BaseVersion"))!.Value);
        Assert.Equal("1.7", reopened.Catalog.GetName(PdfName.Version)?.Value);
        Assert.Equal(PdfVersion.V17, reopened.Version);
        Assert.Equal(SignatureOutcome.ValidIdentityUnknown, SignatureVerifier.Verify(reopened, null, [], CancellationToken.None).Single().Outcome);
    }

    /// <summary>A file that has the version already, or a later one, keeps its catalogue free of /Version.</summary>
    [Theory]
    [InlineData("1.7")]
    [InlineData("2.0")]
    public void Append_ADeclarationTheFileCarries_RaisesNothing(string version)
    {
        byte[] signed;
        using (var doc = PdfDocument.Open(Blank(version)))
            signed = PdfSigner.Sign(doc, 0, Signature(), Own.Value, When);
        using var reopened = PdfDocument.Open(signed);
        Assert.Null(reopened.Catalog!.GetRaw(PdfName.Version));
        Assert.Equal(version, reopened.Version.Text);
    }

    /// <summary>
    /// What a new object of an update needs raises the version too: a JPEG 2000 image added to a 1.4 file (PDF 1.5) — the catalogue,
    /// which the update did not touch, comes along as a copy with /Version. A file that has the version gets no copy.
    /// </summary>
    [Fact]
    public void Append_ANewObjectThatNeedsALaterVersion_RaisesIt()
    {
        static void AddImage(PdfDocument _, IncrementalUpdate update) => update.Add(new PdfStream(
            TestPdf.Dict(("Type", TestPdf.N("XObject")), ("Subtype", TestPdf.N("Image")), ("Filter", TestPdf.N("JPXDecode"))), [0]));

        var old = Blank("1.4");
        using (var raised = PdfDocument.Open(Appended(old, AddImage)))
        {
            Assert.Equal("1.5", raised.Catalog!.GetName(PdfName.Version)?.Value);
            Assert.Equal(1, raised.PageCount);   // the copy of the catalogue still leads to the pages
        }
        var recent = Blank("1.5");
        var appended = Appended(recent, AddImage);
        Assert.DoesNotContain("/Catalog", Latin(appended, recent.Length));
    }

    /// <summary>
    /// An object the update replaces does not pass the chain: its entries stood in the file, and a signature covers them. A dictionary
    /// of a 2.0 file keeps its /NeedsRendering, which the writer of a whole file takes out as deprecated; a new object with the same key
    /// loses it.
    /// </summary>
    [Fact]
    public void Append_AReplacedObject_IsWrittenAsHandedIn_ANewOnePassesTheChain()
    {
        var pdf = TestPdf.Simple(1);
        var old = pdf.Add(TestPdf.Dict(("NeedsRendering", PdfBoolean.True), ("Alt", PdfBoolean.True)));
        var file = pdf.Build(version: "2.0");
        var appended = Appended(file, (_, update) =>
        {
            update.Replace(new PdfObjectId(old, 0), TestPdf.Dict(("NeedsRendering", PdfBoolean.True), ("Ersetzt", PdfBoolean.True)));
            update.Add(TestPdf.Dict(("NeedsRendering", PdfBoolean.True), ("Neu", PdfBoolean.True)));
        });
        using var doc = PdfDocument.Open(appended);
        var replaced = Assert.IsType<PdfDictionary>(doc.Resolve(new PdfObjectId(old, 0)));
        Assert.True(replaced.ContainsKey(PdfName.Get("Ersetzt")));
        Assert.True(replaced.ContainsKey(PdfName.Get("NeedsRendering")));
        var added = Assert.IsType<PdfDictionary>(doc.Resolve(new PdfObjectId(doc.HighestObjectNumber, 0)));
        Assert.True(added.ContainsKey(PdfName.Get("Neu")));
        Assert.False(added.ContainsKey(PdfName.Get("NeedsRendering")));
    }

    /// <summary>
    /// New parts appended to a signed file are written as the file has them, whatever version was asked for: „Speichern unter“ with a
    /// chosen version still appends to a signed file. An image added to a signed 1.7 file with 2.0 asked for carried /IT /StampImage, a
    /// key of 2.0, into the 1.7 file (docs/FEHLERGEDAECHTNIS.md, No. 1340).
    /// </summary>
    [Fact]
    public void Append_NewPartsAreWrittenAsTheFileHasThem_NotAsTheVersionAskedFor()
    {
        byte[] signed;
        using (var unsigned = PdfDocument.Open(Blank("1.7")))
            signed = PdfSigner.Sign(unsigned, 0, Signature(), Own.Value, When);
        using var doc = PdfDocument.Open(signed);
        var saved = PageItem.From(doc);
        var pixels = new byte[20 * 10 * 4];
        for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 3]) = (230, 255);
        var withImage = saved[0].WithElements([.. saved[0].Elements,
            new ImageElement { Rect = new PdfRectangle(100, 600, 200, 650), Image = new RgbaImage(20, 10, pixels) }]);
        Assert.True(AppendedChanges.CanAppend(doc, saved, [withImage]));

        var appended = AppendedChanges.Apply(doc, [withImage], new PdfSaveOptions { Version = "2.0" });
        Assert.Equal(signed, appended.AsSpan(0, signed.Length).ToArray());
        var update = Latin(appended, signed.Length).Replace(" ", "");
        Assert.Contains("/Subtype/Stamp", update);
        Assert.DoesNotContain("/IT/StampImage", update);
        using var reopened = PdfDocument.Open(appended);
        Assert.Equal(PdfVersion.V17, reopened.Version);
    }

    [Theory]
    [InlineData("1.0", "1.4")]
    [InlineData("1.3", "1.4")]
    [InlineData("1.4", "1.4")]
    [InlineData("1.6", "1.6")]
    [InlineData("2.0", "2.0")]
    [InlineData("2.1", "2.0")]
    public void WritableVersion_IsTheVersionOfTheFile_WithinWhatIsWritten(string file, string written) =>
        Assert.Equal(written, PdfWriter.WritableVersion(file).Text);
}
