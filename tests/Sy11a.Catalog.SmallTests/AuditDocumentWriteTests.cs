using Sy11a.Catalog.Cli;
using Sy11a.Gate.FileTree;

namespace Sy11a.Catalog.SmallTests;

// The audit document's link-safe write (#830): the JSON goes through
// TreeReportFile like every report of the fleet, a link below the
// repository root is refused with the shared wording, and a fresh clone
// gets its directories and the document. Real file system.
public sealed class AuditDocumentWriteTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void ASymlinkedOutputDirectoryIsRefusedAndNothingIsWrittenThroughIt()
    {
        string outside = OutDirectory();
        try
        {
            _ = Directory.CreateDirectory(_temp.Combine("catalog"));
            _ = Directory.CreateSymbolicLink(_temp.Combine("catalog", "audit"), outside);

            TreeWriteRefusal? refusal = AuditDocumentBuilder.Write(Document(), _temp.Combine("catalog", "audit", "audit.json"), _temp.Path);

            AssertRefusedAsALink(refusal);
            Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public void ASymlinkedOutputFileIsRefusedAndTheOriginalIsUntouched()
    {
        string outside = OutDirectory();
        try
        {
            string victim = Path.Combine(outside, "victim.json");
            File.WriteAllText(victim, "the original");
            _ = Directory.CreateDirectory(_temp.Combine("catalog"));
            _ = File.CreateSymbolicLink(_temp.Combine("catalog", "audit.json"), victim);

            TreeWriteRefusal? refusal = AuditDocumentBuilder.Write(Document(), _temp.Combine("catalog", "audit.json"), _temp.Path);

            AssertRefusedAsALink(refusal);
            Assert.Equal("the original", File.ReadAllText(victim));
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public void AFreshCloneGetsItsDirectoriesAndTheDocument()
    {
        string output = _temp.Combine("catalog", "audit.json");

        TreeWriteRefusal? refusal = AuditDocumentBuilder.Write(Document(), output, _temp.Path);

        Assert.Null(refusal);
        Assert.True(Directory.Exists(_temp.Combine("catalog")));
        Assert.EndsWith("\n", File.ReadAllText(output), StringComparison.Ordinal);
        Assert.Contains("\"schemaVersion\": 1", File.ReadAllText(output), StringComparison.Ordinal);
    }

    private static AuditDocument Document() => new("all", 1, "10.0.100", [], [], [], []);

    private static string OutDirectory()
    {
        string outside = Path.Combine(Path.GetTempPath(), "sy11a-catalog-out-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(outside);
        return outside;
    }

    private static void AssertRefusedAsALink(TreeWriteRefusal? refusal)
    {
        Assert.NotNull(refusal);
        Assert.StartsWith(TreeWriteMessages.LinkReason, refusal.Reason, StringComparison.Ordinal);
        Assert.Contains("is a symbolic link", refusal.Message, StringComparison.Ordinal);
    }
}
