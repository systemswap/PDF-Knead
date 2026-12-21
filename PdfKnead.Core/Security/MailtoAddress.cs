using System.Text;
using PdfKnead.Core.Localization;

namespace PdfKnead.Core.Security;

/// <summary>
/// What a mail address (mailto, RFC 6068) asks a mail program to do, reduced to what the user is shown before it is opened —
/// for a link of a file and for a code alike. A mail address can do more than name a recipient: add a blind copy, attach a file of this
/// computer (which some mail programs accept), or add header lines through a line break in the subject (RFC 2046, 9: content that
/// makes a program act; docs/FEHLERGEDAECHTNIS.md, No. 1388).
/// </summary>
/// <param name="To">The recipients.</param>
/// <param name="Cc">The recipients of a copy.</param>
/// <param name="Subject">The subject as one line; null if there is none.</param>
/// <param name="Body">The text; null if there is none.</param>
/// <param name="Target">
/// The address to hand to the mail program, written anew from the four parts above; null if it names no recipient.
/// </param>
/// <param name="Warnings">What the address asked for and is not handed on (localised).</param>
public sealed record MailtoAddress(IReadOnlyList<string> To, IReadOnlyList<string> Cc, string? Subject, string? Body, string? Target,
    IReadOnlyList<string> Warnings)
{
    private const string Scheme = "mailto:";

    /// <summary>Reads a mail address.</summary>
    /// <param name="text">The address, beginning with „mailto:“ (in any case).</param>
    /// <param name="display">
    /// Makes a value of the address safe to show in a warning; without one, <see cref="DisplayNames.Safe"/>.
    /// </param>
    /// <returns>
    /// Its parts. Handed on is only what is shown — recipients, copy, subject, text; a blind copy (bcc), attachments (attach) and
    /// anything else are dropped with a warning, as are line breaks in recipients and subject.
    /// </returns>
    public static MailtoAddress Read(string text, Func<string, string>? display = null)
    {
        display ??= DisplayNames.Safe;
        var rest = text.Trim();
        if (rest.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)) rest = rest[Scheme.Length..];
        var q = rest.IndexOf('?');
        var to = new List<string>();
        var cc = new List<string>();
        string? subject = null, body = null;
        var warnings = new List<string>();
        var dropped = new List<string>();
        Add(to, Uri.UnescapeDataString(q < 0 ? rest : rest[..q]));
        if (q >= 0)
            foreach (var part in rest[(q + 1)..].Split('&'))
            {
                var eq = part.IndexOf('=');
                var key = (eq < 0 ? part : part[..eq]).ToLowerInvariant();
                var value = eq < 0 ? "" : Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' '));
                switch (key)
                {
                    case "to":
                        Add(to, value);
                        break;
                    case "cc":
                        Add(cc, value);
                        break;
                    case "subject":
                        subject = OneLine(value);
                        break;
                    case "body":
                        body = value;
                        break;
                    case "bcc":
                        warnings.Add(Tr.T("Die Adresse verlangt eine versteckte Blindkopie an „{0}“ — sie wird nicht übernommen.", display(OneLine(value))));
                        break;
                    case "attach" or "attachment":
                        warnings.Add(Tr.T("Die Adresse verlangt einen Dateianhang („{0}“) — er wird nicht übernommen.", display(OneLine(value))));
                        break;
                    case "":
                        break;
                    default:
                        dropped.Add(display(OneLine(key)));
                        break;
                }
            }
        if (dropped.Count > 0) warnings.Add(Tr.T("Weitere Angaben der Adresse werden nicht übernommen: {0}", string.Join(", ", dropped.Distinct().Take(10))));

        string? target = null;
        if (to.Count > 0 || cc.Count > 0)
        {
            // written anew from what is shown: addresses keep @ and the comma between them readable, everything else is escaped
            var written = new StringBuilder(Scheme).AppendJoin(',', to.Select(Escape));
            var separator = '?';
            Parameter("cc", string.Join(',', cc.Select(Escape)));
            Parameter("subject", subject is null ? null : Uri.EscapeDataString(subject));
            Parameter("body", body is null ? null : Uri.EscapeDataString(body));
            target = written.ToString();

            void Parameter(string name, string? value)
            {
                if (string.IsNullOrEmpty(value)) return;
                written.Append(separator).Append(name).Append('=').Append(value);
                separator = '&';
            }
        }
        return new MailtoAddress(to, cc, subject, body, target, warnings);

        static void Add(List<string> list, string value)
        {
            foreach (var address in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) list.Add(OneLine(address));
        }

        static string Escape(string value) => Uri.EscapeDataString(value).Replace("%40", "@", StringComparison.Ordinal);
    }

    /// <summary>Line breaks (and other control characters) removed: recipients and subject are single header lines.</summary>
    private static string OneLine(string value)
    {
        if (!value.Any(char.IsControl)) return value;
        var b = new StringBuilder(value.Length);
        foreach (var c in value) b.Append(char.IsControl(c) ? ' ' : c);
        return b.ToString();
    }
}
