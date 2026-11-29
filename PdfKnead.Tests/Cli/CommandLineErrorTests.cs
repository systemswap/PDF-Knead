using PdfKnead.Cli;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Tests.Pdf;

namespace PdfKnead.Tests.Cli;

/// <summary>
/// The command line answers a file it cannot open with a message and exit code 1 — also where the file system rejects the name or
/// the access with an exception that is no input/output error: an empty name, a file the user may not read. Both ended the program
/// with an unhandled exception before (exit code 134 under Linux; docs/FEHLERGEDAECHTNIS.md, No. 1299); a script that passed an
/// empty variable as the file saw an abort instead of „file not found“. <see cref="FileErrors"/> names what is reported; the
/// program asks it before it touches the file and for every exception a command ends with.
/// </summary>
public sealed class CommandLineErrorTests
{
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t")]
    public void EmptyName_IsNoFileName(string name)
    {
        Assert.True(FileErrors.IsNoName(name));
        // … and the file system would not answer it with an input/output error: that is why the program asks first
        if (name.Length == 0) Assert.False(FileErrors.IsReported(Assert.ThrowsAny<Exception>(() => PdfDocument.Open(name))));
    }

    [Fact]
    public void OrdinaryName_IsAFileName_MissingFileIsReported()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pdf-knead-fehlt-{Guid.NewGuid():N}.pdf");
        Assert.False(FileErrors.IsNoName(path));
        Assert.True(FileErrors.IsReported(Assert.ThrowsAny<Exception>(() => PdfDocument.Open(path))));
    }

    [Fact]
    public void FileWithoutReadPermission_IsReported()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;   // no permission bits; root reads every file
        var path = Path.Combine(Path.GetTempPath(), $"pdf-knead-gesperrt-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, CraftedFileTests.Build(new Dictionary<int, object>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[]/Count 0>>",
        }));
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.None);
            var failure = Assert.ThrowsAny<Exception>(() => PdfDocument.Open(path));
            Assert.IsNotAssignableFrom<IOException>(failure);   // an access error: the catch for input/output errors did not take it
            Assert.True(FileErrors.IsReported(failure));
        }
        finally
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Delete(path);
        }
    }

    [Fact]
    public void ProgrammingError_IsNotReportedAsAFileError()
    {
        Assert.False(FileErrors.IsReported(new InvalidOperationException()));
        Assert.False(FileErrors.IsReported(new NullReferenceException()));
    }
}
