using Sy11a.Gate;

namespace Sy11a.Test.Tests;

public sealed class CscEvidenceIndexTests
{
    private const string ProjectPath = "/work/App/App.csproj";

    [Fact]
    public void SmallestOrdinalTargetFramework_Wins()
    {
        BuildEvidence record = EvidenceFactory.Record(
            EvidenceFactory.Project(ProjectPath, "net9.0", EvidenceFactory.Csc("nine")),
            EvidenceFactory.Project(ProjectPath, "net10.0", EvidenceFactory.Csc("ten")));

        CscEvidenceIndex index = CscEvidenceIndex.Build([record]);

        Assert.True(index.TryGet(ProjectPath, out CscEvidence? evidence));
        Assert.Equal("net10.0", evidence.TargetFramework);
        Assert.Equal("ten", evidence.Csc.CommandLine);
    }

    [Fact]
    public void EqualTargetFrameworks_FirstRecordWins()
    {
        BuildEvidence first = EvidenceFactory.Record(EvidenceFactory.Project(ProjectPath, "net10.0", EvidenceFactory.Csc("first")));
        BuildEvidence second = EvidenceFactory.Record(EvidenceFactory.Project(ProjectPath, "net10.0", EvidenceFactory.Csc("second")));

        CscEvidenceIndex index = CscEvidenceIndex.Build([first, second]);

        Assert.True(index.TryGet(ProjectPath, out CscEvidence? evidence));
        Assert.Equal("first", evidence.Csc.CommandLine);
        _ = Assert.Single(index.Entries);
    }

    [Fact]
    public void EntryWithoutCsc_IsSkipped_AndTheFirstCscTaskIsUsed()
    {
        BuildEvidence record = EvidenceFactory.Record(
            EvidenceFactory.Project("/work/NoCsc/NoCsc.csproj", "net10.0", EvidenceFactory.Task("Copy")),
            EvidenceFactory.Project(ProjectPath, "net10.0", EvidenceFactory.Task("Copy"), EvidenceFactory.Csc("one"), EvidenceFactory.Csc("two")));

        CscEvidenceIndex index = CscEvidenceIndex.Build([record]);

        Assert.False(index.TryGet("/work/NoCsc/NoCsc.csproj", out _));
        Assert.True(index.TryGet(ProjectPath, out CscEvidence? evidence));
        Assert.Equal("one", evidence.Csc.CommandLine);
    }

    [Fact]
    public void ACompileOnlyInAnotherConfiguration_IsListedNotIndexed()
    {
        BuildEvidence record = EvidenceFactory.RecordWithOtherConfigurations(
            new BuildEvidenceOtherConfiguration(ProjectPath, "Release", ["net10.0"], Compiled: true));

        CscEvidenceIndex index = CscEvidenceIndex.Build([record]);

        Assert.False(index.TryGet(ProjectPath, out _));
        Assert.Empty(index.Entries);
    }

    [Fact]
    public void TryGet_NormalizesItsArgument()
    {
        BuildEvidence record = EvidenceFactory.Record(EvidenceFactory.Project("/work/X.csproj", "net10.0", EvidenceFactory.Csc("x")));

        CscEvidenceIndex index = CscEvidenceIndex.Build([record]);

        Assert.True(index.TryGet("/work/a/../X.csproj", out CscEvidence? evidence));
        Assert.Equal("x", evidence.Csc.CommandLine);
    }
}
