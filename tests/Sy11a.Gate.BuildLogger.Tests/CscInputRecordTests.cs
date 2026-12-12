namespace Sy11a.Gate.BuildLogger.Tests;

// #923: the one owner of the two per-Csc-task recorders routes each logged spec by parameter and rechecks both at TaskFinished.
public sealed class CscInputRecordTests : IDisposable
{
    private readonly LinkedTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Theory]
    [InlineData("AdditionalFiles", true, true)]
    [InlineData("AnalyzerConfigFiles", true, true)]
    [InlineData("Analyzers", false, true)]
    [InlineData("Sources", false, false)]
    public void ASpecIsRoutedByParameter_HashedAndOrRecorded(string parameter, bool hashed, bool recorded)
    {
        _ = _tree.WriteFile("App/x.txt", "x");
        _ = _tree.Dir("App/sub");
        CscInputRecord record = new(_tree.At("App"));

        record.Add("Csc", parameter, "sub/../x.txt");

        Assert.Equal(hashed, record.InputFileHashes() is not null);
        Assert.Equal(recorded, record.TrustPathAgreement() is not null);
    }

    [Fact]
    public void Recheck_ReChecksBothRecorders()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");
        string file = _tree.WriteFile("App/x.txt", "before");
        _ = _tree.Dir("real/sub");
        _ = _tree.Dir("App/swapped");
        CscInputRecord record = new(_tree.At("App"));
        record.Add("Csc", "AdditionalFiles", "swapped/../x.txt");

        File.WriteAllText(file, "after");
        _tree.ReplaceWithLink("App/swapped", _tree.At("real/sub"));
        record.Recheck();

        Assert.Equal("unstable", record.InputFileHashes()!["swapped/../x.txt"]);
        Assert.False(record.TrustPathAgreement()!["swapped/../x.txt"]);
    }
}
