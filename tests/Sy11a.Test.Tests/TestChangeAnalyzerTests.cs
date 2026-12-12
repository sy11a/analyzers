using Sy11a.Gate.Affected;

namespace Sy11a.Test.Tests;

public sealed class TestChangeAnalyzerTests
{
    private const string OneFact = """
        class C
        {
            [Fact]
            public void A()
            {
            }
        }
        """;

    private const string NoTests = """
        class C
        {
            public void A() { }
        }
        """;

    private const string TwoTests = """
        class C
        {
            [Fact]
            public void A() { }

            [Theory]
            public void B() { }
        }
        """;

    private static Dictionary<string, string> Texts(params (string Path, string Text)[] entries)
    {
        Dictionary<string, string> texts = [with(StringComparer.Ordinal)];
        foreach ((string path, string text) in entries)
        {
            texts[path] = text;
        }

        return texts;
    }

    private static ChangedLines Lines(params (string Path, ChangedFileLines Lines)[] entries) => NoRepositoryRoot.Of(entries);

    private static ChangedFileLines Ranges(params (int Start, int End)[] ranges)
        => new(WholeFile: false, [.. ranges.Select(static r => new ChangedLineRange(r.Start, r.End))]);

    private static TestChangeAnalysis Compare(
        string[] sources,
        Dictionary<string, string> baseTexts,
        Dictionary<string, string> headTexts,
        ChangedLines changedLines,
        Func<string, string?>? baseProjectOf = null,
        Func<string, string?>? headProjectOf = null)
    {
        TestChangeInputs inputs = new(
            sources,
            baseTexts,
            headTexts,
            changedLines,
            [],
            baseProjectOf ?? (static _ => "P"),
            headProjectOf ?? (static _ => "P"),
            TestChangeInputs.NoRenames);

        return TestChangeAnalyzer.Compare(inputs, TestContext.Current.CancellationToken);
    }

    private static string FolderProject(string path) => path[..path.IndexOf('/', StringComparison.Ordinal)];

    private static string FactWith(string arguments)
    {
        return $$"""
            class C
            {
                [Fact{{arguments}}]
                public void A() { }
            }
            """;
    }

    [Fact]
    public void RemovedTest_IsDeletedWithPathAndBaseLine()
    {
        TestChangeAnalysis result = Compare(["T.cs"], Texts(("T.cs", OneFact)), Texts(("T.cs", NoTests)), Lines());

        DeletedTest deleted = Assert.Single(result.DeletedTests);
        Assert.Equal("C.A", deleted.Key);
        Assert.Equal("T.cs", deleted.Path);
        Assert.Equal(3, deleted.Line);
        Assert.Equal(DeletedTestReason.Removed, deleted.Reason);
    }

    [Fact]
    public void SameKeyTestAddedInAnotherProject_DoesNotHideTheDeletion()
    {
        TestChangeAnalysis result = Compare(
            ["P1/T.cs", "P2/Other.cs"],
            Texts(("P1/T.cs", OneFact)),
            Texts(("P1/T.cs", NoTests), ("P2/Other.cs", OneFact)),
            Lines(("P2/Other.cs", new ChangedFileLines(WholeFile: true, []))),
            static path => FolderProject(path),
            static path => FolderProject(path));

        DeletedTest deleted = Assert.Single(result.DeletedTests);
        Assert.Equal("C.A", deleted.Key);
        Assert.Equal("P1/T.cs", deleted.Path);
        Assert.Equal(3, deleted.Line);
        Assert.Equal(DeletedTestReason.Removed, deleted.Reason);
    }

    [Fact]
    public void TestWhoseOnlyChangeIsADeletedLine_IsTouched()
    {
        ChangedFileLines deletionInside = new(WholeFile: false, []) { Deletions = [5] };

        TestChangeAnalysis result = Compare(["T.cs"], Texts(("T.cs", OneFact)), Texts(("T.cs", OneFact)), Lines(("T.cs", deletionInside)));

        Assert.Empty(result.DeletedTests);
        Assert.Equal("C.A", Assert.Single(result.TouchedTestKeys));
    }

    [Fact]
    public void TestMovedWithinOneProject_IsTouchedNotDeleted()
    {
        TestChangeAnalysis result = Compare(
            ["P1/Old.cs", "P1/New.cs"],
            Texts(("P1/Old.cs", OneFact)),
            Texts(("P1/Old.cs", NoTests), ("P1/New.cs", OneFact)),
            Lines(("P1/New.cs", new ChangedFileLines(WholeFile: true, []))),
            static path => FolderProject(path),
            static path => FolderProject(path));

        Assert.Empty(result.DeletedTests);
        Assert.Equal("C.A", Assert.Single(result.TouchedTestKeys));
    }

    [Fact]
    public void SkipAddedAtTheHead_IsReportedOnceAtTheHeadPathAndLine()
    {
        string head = "// moved down\n" + FactWith("(Skip = \"later\")");

        TestChangeAnalysis result = Compare(["T.cs"], Texts(("T.cs", OneFact)), Texts(("T.cs", head)), Lines());

        DeletedTest deleted = Assert.Single(result.DeletedTests);
        Assert.Equal("C.A", deleted.Key);
        Assert.Equal(DeletedTestReason.Skipped, deleted.Reason);
        Assert.Equal("T.cs", deleted.Path);
        Assert.Equal(4, deleted.Line);
    }

    [Fact]
    public void SkipAddedInAMovedFile_IsReportedAtTheHeadFile()
    {
        TestChangeAnalysis result = Compare(
            ["P1/Old.cs", "P1/New.cs"],
            Texts(("P1/Old.cs", OneFact)),
            Texts(("P1/Old.cs", NoTests), ("P1/New.cs", FactWith("(Skip = \"x\")"))),
            Lines(),
            static path => FolderProject(path),
            static path => FolderProject(path));

        DeletedTest deleted = Assert.Single(result.DeletedTests);
        Assert.Equal(DeletedTestReason.Skipped, deleted.Reason);
        Assert.Equal("P1/New.cs", deleted.Path);
        Assert.Equal(3, deleted.Line);
    }

    [Fact]
    public void AlreadySkippedAtTheBase_IsNotReported()
    {
        string skipped = FactWith("(Skip = \"x\")");

        TestChangeAnalysis result = Compare(["T.cs"], Texts(("T.cs", skipped)), Texts(("T.cs", skipped)), Lines());

        Assert.Empty(result.DeletedTests);
    }

    [Theory]
    [InlineData("(SkipUnless = \"u\")")]
    [InlineData("(SkipWhen = \"w\")")]
    public void SkipUnlessAndSkipWhen_CountAsSkipped(string arguments)
    {
        TestChangeAnalysis result = Compare(
            ["T.cs"],
            Texts(("T.cs", OneFact)),
            Texts(("T.cs", FactWith(arguments))),
            Lines());

        DeletedTest deleted = Assert.Single(result.DeletedTests);
        Assert.Equal(DeletedTestReason.Skipped, deleted.Reason);
    }

    [Fact]
    public void SkipRemoved_IsNotReported()
    {
        TestChangeAnalysis result = Compare(
            ["T.cs"],
            Texts(("T.cs", FactWith("(Skip = \"x\")"))),
            Texts(("T.cs", OneFact)),
            Lines());

        Assert.Empty(result.DeletedTests);
    }

    [Fact]
    public void MethodThatLostItsFact_IsDeleted()
    {
        string head = OneFact.Replace("[Fact]", string.Empty, StringComparison.Ordinal);

        TestChangeAnalysis result = Compare(["T.cs"], Texts(("T.cs", OneFact)), Texts(("T.cs", head)), Lines());

        Assert.Equal("C.A", Assert.Single(result.DeletedTests).Key);
    }

    [Fact]
    public void TestMovedToAnotherChangedFile_IsTouchedNotDeleted()
    {
        TestChangeAnalysis result = Compare(
            ["Old.cs", "New.cs"],
            Texts(("Old.cs", OneFact)),
            Texts(("Old.cs", NoTests), ("New.cs", OneFact)),
            Lines(("New.cs", new ChangedFileLines(WholeFile: true, []))));

        Assert.Empty(result.DeletedTests);
        Assert.Equal("C.A", Assert.Single(result.TouchedTestKeys));
    }

    [Fact]
    public void AddedTest_IsTouched()
    {
        TestChangeAnalysis result = Compare(["T.cs"], Texts(("T.cs", OneFact)), Texts(("T.cs", TwoTests)), Lines());

        Assert.Equal("C.B", Assert.Single(result.TouchedTestKeys));
        Assert.Empty(result.DeletedTests);
    }

    [Fact]
    public void TestWhoseLinesAreChanged_IsTouched()
    {
        // The method spans lines 3 to 6.
        TestChangeAnalysis result = Compare(
            ["T.cs"],
            Texts(("T.cs", OneFact)),
            Texts(("T.cs", OneFact)),
            Lines(("T.cs", Ranges((5, 5)))));

        Assert.Equal("C.A", Assert.Single(result.TouchedTestKeys));
        Assert.Empty(result.DeletedTests);
    }

    [Fact]
    public void TestWhoseLinesAreNotChanged_IsNeitherTouchedNorDeleted()
    {
        TestChangeAnalysis result = Compare(
            ["T.cs"],
            Texts(("T.cs", OneFact)),
            Texts(("T.cs", OneFact)),
            Lines(("T.cs", Ranges((1, 2)))));

        Assert.Empty(result.TouchedTestKeys);
        Assert.Empty(result.DeletedTests);
    }

    [Fact]
    public void DeletedFile_DeletesAllItsTests()
    {
        TestChangeAnalysis result = Compare(["T.cs"], Texts(("T.cs", TwoTests)), Texts(), Lines(("T.cs", Ranges())));

        Assert.Equal(2, result.DeletedTests.Count);
        Assert.Equal("C.A", result.DeletedTests[0].Key);
        Assert.Equal("C.B", result.DeletedTests[1].Key);
        Assert.Empty(result.TouchedTestKeys);
    }

    [Fact]
    public void NewFile_TouchesAllItsTests()
    {
        TestChangeAnalysis result = Compare(
            ["T.cs"],
            Texts(),
            Texts(("T.cs", TwoTests)),
            Lines(("T.cs", new ChangedFileLines(WholeFile: true, []))));

        Assert.Equal(2, result.TouchedTestKeys.Count);
        Assert.Contains("C.A", result.TouchedTestKeys, StringComparer.Ordinal);
        Assert.Contains("C.B", result.TouchedTestKeys, StringComparer.Ordinal);
        Assert.Empty(result.DeletedTests);
    }

    [Fact]
    public void ProjectOf_IsTheNearestAncestorWithACsproj()
    {
        string? project = TestChangeAnalyzer.ProjectOf(["Outer/Outer.csproj"], "Outer/Inner/Deep/T.cs");

        Assert.Equal("Outer", project);
    }

    [Fact]
    public void ProjectOf_PicksTheDeepestOfTwoNestedProjects()
    {
        string? project = TestChangeAnalyzer.ProjectOf(
            ["Outer/Outer.csproj", "Outer/Inner/Inner.csproj"],
            "Outer/Inner/Deep/T.cs");

        Assert.Equal("Outer/Inner", project);
    }

    [Fact]
    public void ProjectOf_PrefersTheFilesOwnDirectory()
    {
        string? project = TestChangeAnalyzer.ProjectOf(["Outer/Inner/Inner.csproj"], "Outer/Inner/T.cs");

        Assert.Equal("Outer/Inner", project);
    }

    [Fact]
    public void ProjectOf_RootProject_IsTheEmptyString()
    {
        string? project = TestChangeAnalyzer.ProjectOf(["Root.csproj"], "Dir/T.cs");

        Assert.Equal(string.Empty, project);
    }

    [Fact]
    public void ProjectOf_WithNoProject_IsNull()
    {
        string? project = TestChangeAnalyzer.ProjectOf(["Other/Other.csproj"], "Dir/T.cs");

        Assert.Null(project);
    }

    [Fact]
    public void ProjectOf_PrefixThatIsNotADirectoryBoundary_DoesNotOwnThePath()
    {
        string? project = TestChangeAnalyzer.ProjectOf(["src/App.csproj"], "src/AppTests/T.cs");

        Assert.Equal("src", project);
        Assert.Null(TestChangeAnalyzer.ProjectOf(["src/App/App.csproj"], "src/AppTests/T.cs"));
    }

    [Fact]
    public void ProjectOf_ResolvesForwardSlashPaths()
    {
        string? project = TestChangeAnalyzer.ProjectOf(["src/App/App.csproj"], "src/App/Sub/T.cs");

        Assert.Equal("src/App", project);
    }

    [Fact]
    public void WholeTestProjectDeleted_WithADecoyInAFileWithoutAProject_IsStillRemoved()
    {
        TestChangeAnalysis result = Compare(
            ["tests/P/T.cs", "Decoy.cs"],
            Texts(("tests/P/T.cs", OneFact)),
            Texts(("Decoy.cs", OneFact)),
            Lines(("Decoy.cs", new ChangedFileLines(WholeFile: true, []))),
            static path => path.StartsWith("tests/P/", StringComparison.Ordinal) ? "tests/P" : null,
            static _ => null);

        DeletedTest deleted = Assert.Single(result.DeletedTests);
        Assert.Equal("C.A", deleted.Key);
        Assert.Equal("tests/P/T.cs", deleted.Path);
        Assert.Equal(DeletedTestReason.Removed, deleted.Reason);
    }

    [Fact]
    public void WholeTestProjectDeleted_WithADecoyInAnotherRealProject_IsStillRemoved()
    {
        TestChangeAnalysis result = Compare(
            ["tests/P/T.cs", "other/Decoy.cs"],
            Texts(("tests/P/T.cs", OneFact)),
            Texts(("other/Decoy.cs", OneFact)),
            Lines(("other/Decoy.cs", new ChangedFileLines(WholeFile: true, []))),
            static path => path.StartsWith("tests/P/", StringComparison.Ordinal) ? "tests/P" : "other",
            static _ => "other");

        DeletedTest deleted = Assert.Single(result.DeletedTests);
        Assert.Equal("tests/P/T.cs", deleted.Path);
        Assert.Equal(DeletedTestReason.Removed, deleted.Reason);
    }

    [Fact]
    public void BaseFileWithoutAProject_IsDeleted_WhenItsTestIsGoneFromThatPathEvenIfTheKeyExistsElsewhere()
    {
        TestChangeAnalysis result = Compare(
            ["T.cs", "Other.cs"],
            Texts(("T.cs", OneFact)),
            Texts(("T.cs", NoTests), ("Other.cs", OneFact)),
            Lines(("Other.cs", new ChangedFileLines(WholeFile: true, []))),
            static _ => null,
            static _ => "P");

        DeletedTest deleted = Assert.Single(result.DeletedTests);
        Assert.Equal("C.A", deleted.Key);
        Assert.Equal("T.cs", deleted.Path);
        Assert.Equal(DeletedTestReason.Removed, deleted.Reason);
    }

    [Fact]
    public void BaseFileWithoutAProject_IsNotReported_WhenTheKeyIsStillInTheSamePath()
    {
        TestChangeAnalysis result = Compare(
            ["T.cs"],
            Texts(("T.cs", OneFact)),
            Texts(("T.cs", OneFact)),
            Lines(),
            static _ => null,
            static _ => null);

        Assert.Empty(result.DeletedTests);
    }

    [Fact]
    public void ProjectMovedToAnotherDirectory_IsReportedRemoved()
    {
        // Intended, conservative behaviour: both projects are real but differ
        // (old/P to new/P), so the moved test is not matched across them and
        // is reported as removed. A report-only false positive is preferred
        // over a decoy hiding a real deletion.
        TestChangeAnalysis result = Compare(
            ["old/P/T.cs", "new/P/T.cs"],
            Texts(("old/P/T.cs", OneFact)),
            Texts(("new/P/T.cs", OneFact)),
            Lines(("new/P/T.cs", new ChangedFileLines(WholeFile: true, []))),
            static path => path.StartsWith("old/", StringComparison.Ordinal) ? "old/P" : "new/P",
            static path => path.StartsWith("old/", StringComparison.Ordinal) ? "old/P" : "new/P");

        DeletedTest deleted = Assert.Single(result.DeletedTests);
        Assert.Equal("old/P/T.cs", deleted.Path);
        Assert.Equal(DeletedTestReason.Removed, deleted.Reason);
    }

    [Theory]
    [InlineData("notes.txt")]
    [InlineData("T.csproj")]
    [InlineData("T.cs.bak")]
    public void NonCsPaths_AreIgnored(string path)
    {
        TestChangeAnalysis result = Compare(
            [path],
            Texts((path, OneFact)),
            Texts((path, NoTests)),
            Lines((path, new ChangedFileLines(WholeFile: true, []))));

        Assert.Empty(result.DeletedTests);
        Assert.Empty(result.TouchedTestKeys);
    }
}
