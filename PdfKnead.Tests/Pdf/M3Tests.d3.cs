using System.Text;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Security;
using PdfKnead.Core.Scanning;
using PdfKnead.Core.Scanning.Escl;
using PdfKnead.Core.Security;
using PdfKnead.Tests.Ui;
using PdfKnead.ViewModels;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// Module M3 (file structure), second reading of the lines on the media type of PDF (RFC 8118): the name proposed for saving a PDF file.
/// </summary>
public sealed partial class M3NormTests
{
    /// <summary>
    /// RFC 8118, 8, sentence 17: the file extension of a PDF file is .pdf. The name the program proposes for saving one ends in it,
    /// whatever the document was opened as: an extension „.pdf“ stays as written, another one is replaced, a missing one added; a name
    /// that is nothing but an extension keeps what stands behind the full stop; a directional formatting character is left out; a note
    /// for a copy stands before the extension. Nothing is proposed where nothing is left of the name.
    /// </summary>
    [Theory]
    [InlineData("bericht.pdf", null, "bericht.pdf")]
    [InlineData("SCAN.PDF", null, "SCAN.PDF")]
    [InlineData("bericht.dat", null, "bericht.pdf")]
    [InlineData("bericht", null, "bericht.pdf")]
    [InlineData("bericht.exe", null, "bericht.pdf")]
    [InlineData("Rechnung\u202Efdp.exe", null, "Rechnungfdp.pdf")]
    [InlineData(".exe", null, "exe.pdf")]
    [InlineData("bericht.dat", "(Druck)", "bericht (Druck).pdf")]
    [InlineData("SCAN.PDF", "(Seiten 1-3)", "SCAN (Seiten 1-3).pdf")]
    [InlineData("\u202E", null, "")]
    [InlineData("", null, "")]
    [InlineData(null, null, "")]
    public void D3_ProposedNameOfAPdfFile_EndsInPdf_WhateverTheDocumentWasOpenedAs(string? name, string? note, string expected) =>
        Assert.Equal(expected, DisplayNames.PdfFileName(name, note));

    /// <summary>
    /// The capabilities of an invented eSCL scanner: one flatbed input with black and white, grey and colour at 300 dpi and the transfer
    /// formats given, each written as the device would name it.
    /// </summary>
    private static string D3Capabilities(params string[] formats) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <scan:ScannerCapabilities xmlns:scan="http://schemas.hp.com/imaging/escl/2011/05/03" xmlns:pwg="http://www.pwg.org/schemas/2010/12/sm">
          <pwg:Version>2.63</pwg:Version>
          <pwg:MakeAndModel>Beispiel Büro 2000</pwg:MakeAndModel>
          <scan:Platen>
            <scan:PlatenInputCaps>
              <scan:MinWidth>16</scan:MinWidth>
              <scan:MaxWidth>2550</scan:MaxWidth>
              <scan:MinHeight>16</scan:MinHeight>
              <scan:MaxHeight>3508</scan:MaxHeight>
              <scan:SettingProfiles>
                <scan:SettingProfile>
                  <scan:ColorModes>
                    <scan:ColorMode>BlackAndWhite1</scan:ColorMode>
                    <scan:ColorMode>Grayscale8</scan:ColorMode>
                    <scan:ColorMode>RGB24</scan:ColorMode>
                  </scan:ColorModes>
                  <scan:DocumentFormats>
                    {string.Concat(formats.Select(f => $"<pwg:DocumentFormat>{f}</pwg:DocumentFormat><scan:DocumentFormatExt>{f}</scan:DocumentFormatExt>"))}
                  </scan:DocumentFormats>
                  <scan:SupportedResolutions>
                    <scan:DiscreteResolutions>
                      <scan:DiscreteResolution><scan:XResolution>300</scan:XResolution><scan:YResolution>300</scan:YResolution></scan:DiscreteResolution>
                    </scan:DiscreteResolutions>
                  </scan:SupportedResolutions>
                </scan:SettingProfile>
              </scan:SettingProfiles>
            </scan:PlatenInputCaps>
          </scan:Platen>
        </scan:ScannerCapabilities>
        """;

    /// <summary>
    /// What the program makes of a scanner with the formats given: the colour modes it offers, and for a scan in colour, grey and black and
    /// white the colour mode and the media type (without parameters) of the request — or that the request is refused.
    /// </summary>
    private static string D3Offer(params string[] formats)
    {
        var caps = EsclCapabilities.Read(Encoding.UTF8.GetBytes(D3Capabilities(formats))) ?? throw new Xunit.Sdk.XunitException("nicht gelesen");
        var modes = string.Join(", ", caps.ToScanCapabilities(EsclInput.Platen).ColorModes);
        string Request(ScanColorMode mode)
        {
            try
            {
                var request = EsclScanRequest.Choose(caps, new ScanSettings("Platen", 300, mode));
                return $"{request.ColorMode} als {request.Format.Split(';')[0].Trim().ToLowerInvariant()}";
            }
            catch (ScanException e)
            {
                return "abgelehnt: " + e.Message;
            }
        }
        return $"Farbarten {modes}; Farbe {Request(ScanColorMode.Color)}; Grau {Request(ScanColorMode.Gray)}; " +
               $"Schwarzweiß {Request(ScanColorMode.BlackWhite)}";
    }

    /// <summary>
    /// RFC 2046, 1, sentence 16: an implementation ignores every parameter whose name it does not recognise. A scanner names its transfer
    /// formats as media types; one names only „image/jpeg; q=0.9“, another „image/png;x-stufe=1“ (without a space) beside „image/jpeg“. The
    /// colour modes offered and the requests for a scan in colour, grey and black and white are the same as for the same formats without
    /// parameters, and for the same formats in another case (RFC 2045, 5.1). Compared as whole strings, „image/jpeg; q=0.9“ alone would
    /// allow no request at all, and „image/png;x-stufe=1“ would lose black and white (docs/FEHLERGEDAECHTNIS.md, No. 1394).
    /// </summary>
    [Theory]
    [InlineData(new[] { "image/jpeg; q=0.9" }, new[] { "image/jpeg" })]
    [InlineData(new[] { "image/png;x-stufe=1", "image/jpeg" }, new[] { "image/png", "image/jpeg" })]
    [InlineData(new[] { "IMAGE/PNG", "Image/Jpeg" }, new[] { "image/png", "image/jpeg" })]
    public void D3_EsclFormatsWithUnknownParameters_ParametersIgnored_SameOfferAndRequests(string[] withParameters, string[] without)
    {
        Assert.DoesNotContain("abgelehnt", D3Offer(without), StringComparison.Ordinal);
        Assert.Equal(D3Offer(without), D3Offer(withParameters));
    }
}

/// <summary>The same lines where the window carries the rule: the names „Speichern“ and „Speichern unter“ propose.</summary>
[Collection(nameof(UiCollection))]
public sealed class M3NormD3UiTests
{
    /// <summary>
    /// RFC 8118, 8, sentence 17 (Speichern): a PDF file opened under the name „bericht-d3.dat“ — „Speichern unter“ proposes
    /// „bericht-d3.pdf“. (The dialogue is cancelled; nothing is written.)
    /// </summary>
    [Fact]
    public void D3_FileOpenedUnderAnotherExtension_SaveAs_ProposedNameEndsInPdf()
    {
        var path = TestFiles.Write(TestPdf.Simple(1).Build(), "bericht-d3.dat");
        UiSession.Run(async () =>
        {
            var vm = new MainViewModel();
            try
            {
                await vm.OpenAsync([path]);
                Assert.Single(vm.Documents);
                string? proposed = null;
                vm.PickSavePath = (_, name, _) =>
                {
                    proposed = name;
                    return Task.FromResult<string?>(null);
                };
                await vm.SaveAsCommand.ExecuteAsync(null);
                Assert.Equal("bericht-d3.pdf", proposed);
            }
            finally
            {
                vm.AskSaveChanges = _ => Task.FromResult(SaveChoice.Discard);
                foreach (var d in vm.Documents.ToList()) d.Dispose();
            }
        });
    }

    /// <summary>A wrapper (ISO 32000-2, 7.6.7) whose encrypted payload is the attachment of the name given (password „geheim“).</summary>
    private static byte[] D3Wrapper(string name)
    {
        var payload = TestPdf.Simple(2).Build(cipher: PdfCipher.Aes256, user: "geheim", owner: "chef", version: "2.0");
        var pdf = TestPdf.Simple(1);
        var text = new PdfString(PdfTextEncoding.Encode(name));
        var file = pdf.Add(new PdfStream(TestPdf.Dict(("Type", TestPdf.N("EmbeddedFile")), ("Subtype", TestPdf.N("application/pdf"))), payload));
        var spec = pdf.Add(TestPdf.Dict(("Type", TestPdf.N("Filespec")), ("F", text), ("UF", text), ("AFRelationship", TestPdf.N("EncryptedPayload")),
            ("EF", TestPdf.Dict(("F", TestPdf.Ref(file)))),
            ("EP", TestPdf.Dict(("Type", TestPdf.N("EncryptedPayload")), ("Subtype", TestPdf.N("MeinVerfahren")), ("Version", TestPdf.N("1"))))));
        var catalog = (PdfDictionary)pdf.Get(pdf.RootNumber);
        catalog.Set(PdfName.Get("AF"), new PdfArray([TestPdf.Ref(spec)]));
        catalog.Set(PdfName.Get("Names"), TestPdf.Dict(("EmbeddedFiles", TestPdf.Dict(("Names", new PdfArray([text, TestPdf.Ref(spec)]))))));
        return pdf.Build(version: "2.0");
    }

    /// <summary>
    /// RFC 8118, 8, sentences 17 and 18 (side Fremdes, Fall): the file extension of a PDF file is .pdf. A wrapper whose encrypted payload is
    /// the attachment „Rechnung“ U+202E „fdp.exe“ (it reads „Rechnungexe.pdf“), and one whose payload is „bericht.exe“: the payload is opened
    /// after the question with its password, then „Speichern“ and „Speichern unter“ are chosen. Expected (finding d3-P1, with the decision on
    /// F16): every name the dialogue proposes ends in .pdf. (Each dialogue is cancelled; nothing is written.) Named after the attachment as
    /// it stands, the document would be offered as „Rechnungfdp.exe“ and „bericht.exe“ (docs/FEHLERGEDAECHTNIS.md, No. 1392).
    /// </summary>
    [Theory]
    [InlineData("Rechnung\u202Efdp.exe")]
    [InlineData("bericht.exe")]
    public void D3_PayloadOfAWrapperNamedExe_SaveAndSaveAs_ProposedNameEndsInPdf(string attachment)
    {
        var path = TestFiles.Write(D3Wrapper(attachment), "huelle-d3.pdf");
        UiSession.Run(async () =>
        {
            var vm = new MainViewModel();
            try
            {
                vm.AskChoice = (_, _, _, _) => Task.FromResult(1);
                vm.AskPassword = (_, wrong) => Task.FromResult<string?>(wrong ? null : "geheim");
                await vm.OpenAsync([path]);
                Assert.Equal(2, vm.Documents.Count);
                var payload = vm.SelectedDocument!;
                Assert.True(payload.IsUntitled);
                var proposed = new List<(string Title, string Name)>();
                vm.PickSavePath = (title, name, _) =>
                {
                    proposed.Add((title, name));
                    return Task.FromResult<string?>(null);
                };
                await vm.SaveCommand.ExecuteAsync(null);
                Assert.Equal(payload, vm.SelectedDocument);
                await vm.SaveAsCommand.ExecuteAsync(null);

                Assert.Equal(2, proposed.Count);
                Assert.All(proposed, p => Assert.EndsWith(".pdf", p.Name, StringComparison.Ordinal));
            }
            finally
            {
                vm.AskSaveChanges = _ => Task.FromResult(SaveChoice.Discard);
                foreach (var d in vm.Documents.ToList()) d.Dispose();
            }
        });
    }
}
