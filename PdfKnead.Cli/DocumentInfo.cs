using PdfKnead.Core.Localization;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Security;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Cli;

/// <summary>
/// <c>pdf-knead info &lt;file&gt;</c>: what a file says about itself and what the program found on opening it — version, pages and size,
/// the entries of the document information dictionary, the standards the file names, its protection and the rights it grants, the size of
/// the first page and the notes of the reader.
/// </summary>
internal static class DocumentInfo
{
    /// <summary>The rows of the command in the order they are printed; a row without a value is left out.</summary>
    /// <param name="doc">The document.</param>
    /// <returns>Label and value of every row.</returns>
    internal static List<(string Label, string Value)> Rows(PdfDocument doc)
    {
        var rows = new List<(string Label, string Value)>();
        var info = doc.Info;
        void Row(string label, object? value)
        {
            if (value is null || $"{value}" is not { Length: > 0 } text) return;
            rows.Add((label, text));
        }

        Row(Tr.T("PDF-Version"), doc.Version);
        Row(Tr.T("Seiten"), doc.PageCount);
        Row(Tr.T("Objekte"), doc.ObjectCount);
        Row(Tr.T("Dateigröße"), doc.FileSize.ToString("N0", Tr.Culture) + " B");
        Row(Tr.T("Titel"), info.Title);
        Row(Tr.T("Autor"), info.Author);
        Row(Tr.T("Erstellt mit"), info.Creator);
        Row(Tr.T("PDF erzeugt von"), info.Producer);
        Row(Tr.T("Erstellt am"), info.Created);
        Row(Tr.T("Geändert am"), info.Modified);
        if (ConformanceClaims.Read(doc) is { } claims)
        {
            Row(Tr.T("Kennzeichnungen"), claims.NotChecked);
            foreach (var uri in claims.Declarations) Row(Tr.T("Erklärung"), uri);
        }
        if (doc.Security is { } s)
        {
            Row(Tr.T("Schutz"), $"R{s.Revision}, {s.StreamCipher}, {s.KeyBits} Bit, {(s.IsOwner ? Tr.T("Besitzer") : Tr.T("Benutzer"))}, {s.Permissions}");
            // what the file lets the one who opened it do, by the rule the program itself follows (the bits above are the value of /P)
            var rights = DocumentRights.Of(doc);
            (bool Granted, string Name)[] granted =
            [
                (rights.Print, Tr.T("Drucken")), (rights.Print && !rights.PrintLowResolutionOnly, Tr.T("Drucken in hoher Auflösung")),
                (rights.Copy, Tr.T("Kopieren")), (rights.ModifyContent, Tr.T("Ändern")), (rights.Annotate, Tr.T("Kommentieren")),
                (rights.FillForms, Tr.T("Formulare ausfüllen")), (rights.EditPages, Tr.T("Seiten zusammenstellen")),
            ];
            Row(Tr.T("Rechte"), rights.All ? Tr.T("Die Datei erlaubt alles.") : granted.Any(g => g.Granted)
                ? string.Join(", ", granted.Where(g => g.Granted).Select(g => g.Name)) : Tr.T("nichts"));
        }
        if (doc.Security is not null && doc.Integrity is { State: not MacState.None } mac)
            Row("MAC", $"{mac.State}{(mac.Detail is null ? "" : " — " + mac.Detail)}{(mac.EmptyUserPassword ? " (leeres Benutzerpasswort)" : "")}");
        if (doc.Pages.Count > 0) Row(Tr.T("Seitengröße"), PageFormat.Describe(doc.Pages[0].Width, doc.Pages[0].Height));
        foreach (var problem in doc.Problems) Row(Tr.T("Hinweis"), problem);
        return rows;
    }

    /// <summary>Prints the rows, the labels in one column.</summary>
    /// <param name="doc">The document.</param>
    internal static void Print(PdfDocument doc)
    {
        foreach (var (label, value) in Rows(doc)) Console.WriteLine($"{label + ":",-22}{value}");
    }
}
