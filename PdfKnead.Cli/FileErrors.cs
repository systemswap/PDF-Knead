using PdfKnead.Core.Pdf;

namespace PdfKnead.Cli;

/// <summary>
/// What the command line answers with a message and exit code 1 instead of ending with an unhandled exception: a name that names
/// no file, and the failures of opening, reading or writing a file. The file system reports some of them with exceptions that are
/// no input/output errors — an empty name as an argument error, a file the user may not read as an access error; both ended the
/// program with an abort (docs/FEHLERGEDAECHTNIS.md, No. 1299).
/// </summary>
internal static class FileErrors
{
    /// <summary>Whether <paramref name="name"/> cannot name a file, folder or font: it is empty or white space only.</summary>
    /// <param name="name">The argument the command takes as its file.</param>
    /// <returns>True if no file system call should be tried with it.</returns>
    public static bool IsNoName(string? name) => string.IsNullOrWhiteSpace(name);

    /// <summary>Whether <paramref name="failure"/> is a failure of a file or of its content that is reported as a message.</summary>
    /// <param name="failure">The exception a command ended with.</param>
    /// <returns>True for a damaged or refused PDF file, an input/output error and a refused access.</returns>
    public static bool IsReported(Exception failure) => failure is PdfException or IOException or UnauthorizedAccessException;
}
