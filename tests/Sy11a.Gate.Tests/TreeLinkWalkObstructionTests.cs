using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The one canonical walk of the report path (case 0009 R-002, #794): a link whose holding directory is outside the tree is followed, the
/// first link whose holding directory is the tree or under it is refused, and the obstruction is named two ways: the real path and the
/// caller's spelling. Real file system. Each row of the table is a scenario (see <see cref="LinkLab"/>), the output path, the root,
/// the real path of the obstruction and the caller's spelling of the way to it.
/// </summary>
public sealed class TreeLinkWalkObstructionTests
{
    [Theory]
    // An alias of a subdirectory: the real path is below the root, the spelling is the caller's.
    [InlineData("make {R}/docs/keep.md; dir-link {R}/docs/artifacts -> {O}; dir-link {H}/b -> {R}/docs", "{H}/b/artifacts/sy11a-docs/check.sarif", "{R}", "{R}/docs/artifacts", "{H}/b/artifacts")]
    // A chain of outside links is followed to the tree.
    [InlineData("dir-link {R}/artifacts -> {O}; dir-link {H}/second -> {R}; dir-link {H}/first -> {H}/second", "{H}/first/artifacts/sy11a-docs/check.sarif", "{R}", "{R}/artifacts", "{H}/first/artifacts")]
    // An in-tree link back at the root is found.
    [InlineData("dir-link {R}/self -> .", "{R}/self/artifacts/sy11a-docs/check.sarif", "{R}", "{R}/self", "{R}/self")]
    // A link of the tree refused, not followed.
    [InlineData("dir-link {R}/docs/link -> {O}", "{R}/docs/link/x.md", "{R}", "{R}/docs/link", "{R}/docs/link")]
    // An outside link whose target meets an in-tree link hands it back.
    [InlineData("dir-link {R}/in -> {O}; dir-link {H}/out -> {R}", "{H}/out/in/x.md", "{R}", "{R}/in", "{H}/out/in")]
    // A link at artifacts or at the tool directory.
    [InlineData("dir-link {R}/artifacts -> {O}", "{R}/artifacts/sy11a-docs/check.sarif", "{R}", "{R}/artifacts", "{R}/artifacts")]
    [InlineData("dir-link {R}/artifacts/sy11a-docs -> {O}", "{R}/artifacts/sy11a-docs/check.sarif", "{R}", "{R}/artifacts/sy11a-docs", "{R}/artifacts/sy11a-docs")]
    // The report file itself is a link, whether its target is there or not.
    [InlineData("make {O}/victim.txt; file-link {R}/artifacts/sy11a-docs/check.sarif -> {O}/victim.txt", "{R}/artifacts/sy11a-docs/check.sarif", "{R}", "{R}/artifacts/sy11a-docs/check.sarif", "{R}/artifacts/sy11a-docs/check.sarif")]
    [InlineData("file-link {R}/artifacts/sy11a-docs/check.sarif -> {O}/victim.txt", "{R}/artifacts/sy11a-docs/check.sarif", "{R}", "{R}/artifacts/sy11a-docs/check.sarif", "{R}/artifacts/sy11a-docs/check.sarif")]
    // The first link on the way is the one reported.
    [InlineData("dir-link {R}/artifacts -> {O}; make {O}/sy11a-docs/keep.txt; file-link {O}/sy11a-docs/check.sarif -> {O}/keep.txt", "{R}/artifacts/sy11a-docs/check.sarif", "{R}", "{R}/artifacts", "{R}/artifacts")]
    // A loop inside the tree: the first link of the loop is the obstruction.
    [InlineData("dir-link {R}/a -> b; dir-link {R}/b -> a", "{R}/a/x", "{R}", "{R}/a", "{R}/a")]
    public void FirstObstruction_NamesTheRealPathAndTheCallersSpelling(string scenario, string path, string root, string expectedPath, string expectedSpelled)
        => LinkLab.CheckObstruction(scenario, path, root, expectedPath, expectedSpelled);

    [Theory]
    // A path without an in-tree link has none.
    [InlineData("dir-link {H}/repo -> {R}", "{R}/artifacts/sy11a-docs/check.sarif", "{R}")]
    [InlineData("dir-link {H}/repo -> {R}", "{H}/repo/artifacts/sy11a-docs/check.sarif", "{H}/repo")]
    [InlineData("dir-link {H}/repo -> {R}", "{H}/repo/artifacts/sy11a-docs/check.sarif", "{R}")]
    [InlineData("make {R}/artifacts/sy11a-docs/other.txt", "{R}/artifacts/sy11a-docs/check.sarif", "{R}")]
    [InlineData("make {R}/artifacts/sy11a-docs/other.txt", "{R}/missing/deeper/check.sarif", "{R}")]
    // A link outside the tree to a place outside is no finding.
    [InlineData("dir-link {H}/l -> {O}", "{H}/l/check.sarif", "{R}")]
    [InlineData("mkdir {H}/real; dir-link {H}/link -> {H}/real", "{H}/link/x.md", "{R}")]
    [InlineData("mkdir {H}/real; dir-link {H}/link -> real", "{H}/link/x.md", "{R}")]
    [InlineData("file-link {H}/dangling -> nowhere", "{H}/dangling/x.md", "{R}")]
    // The root itself reached through a link is not a finding.
    [InlineData("dir-link {H}/checkout -> {O}", "{H}/checkout/artifacts/sy11a-docs/check.sarif", "{H}/checkout")]
    // An output outside the root, and the links in it, are the caller's choice.
    [InlineData("make {O}/out/keep.txt", "{O}/out/check.sarif", "{R}")]
    [InlineData("make {O}/out/keep.txt; file-link {O}/out/linked.sarif -> {H}/victim", "{O}/out/linked.sarif", "{R}")]
    [InlineData("make {O}/out/keep.txt; file-link {O}/out/linked.sarif -> {H}/victim; dir-link {O}/linkdir -> {H}", "{O}/linkdir/check.sarif", "{R}")]
    public void FirstObstruction_AWayWithoutALinkInTheTreeIsClear(string scenario, string path, string root)
        => LinkLab.CheckObstruction(scenario, path, root, expectedPath: null, expectedSpelled: null);

    [Fact]
    public void FirstObstruction_ARelativeTargetAboveTheTreeLeadsToALinkOfTheTreeAndItIsRefused()
    {
        // `side/into -> ../work/artifacts` is relative: it is taken from the directory of the link, and `work/artifacts` (the tree's own link, out of the tree) is found.
        using LinkLab lab = LinkLab.With("mkdir {H}/side; mkdir {H}/work; dir-link {H}/work/artifacts -> {O}; dir-link {H}/side/into -> ../work/artifacts");

        TreeObstruction? found = TreeLinkWalk.FirstObstruction(lab.Resolve("{H}/side/into/sy11a-docs/check.sarif"), lab.Resolve("{H}/work"));

        _ = Assert.NotNull(found);
        Assert.Equal(lab.Resolve("{H}/work/artifacts"), found.Value.Path);
        Assert.Equal(lab.Resolve("{H}/side/into"), found.Value.Spelled);
        Assert.False(found.Value.Unreadable);
        lab.AssertOutsideUntouched();
    }

    [Fact]
    public void FirstObstruction_ARelativeTargetThatEntersTheTreeAndLeavesItAgainWritesOutsideAndIsClear()
    {
        // The `..` of the target takes the walk back out of the tree: the place the write lands is outside the root, and no link of the tree is on the way.
        using LinkLab lab = LinkLab.With("mkdir {H}/side; mkdir {H}/work/docs; mkdir {H}/out; dir-link {H}/side/into -> ../work/docs/../../out");

        TreeObstruction? found = TreeLinkWalk.FirstObstruction(lab.Resolve("{H}/side/into/check.sarif"), lab.Resolve("{H}/work"));

        Assert.Null(found);
        File.WriteAllText(lab.Resolve("{H}/side/into/check.sarif"), "x");
        Assert.True(File.Exists(lab.Resolve("{H}/out/check.sarif")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(lab.Resolve("{H}/work/docs")));
        Assert.False(File.Exists(lab.Resolve("{H}/work/check.sarif")));
    }

    [Fact]
    public void FirstObstruction_ALinkLoopOutsideTheTreeIsUnreadableNotAnIoError()
    {
        // Deps' ruling: a loop fails closed as an unreadable obstruction, it does not throw.
        using LinkLab lab = LinkLab.With("dir-link {H}/a -> {H}/b; dir-link {H}/b -> {H}/a");

        lab.AssertUnreadableObstruction("{H}/a/x", "{R}");
        lab.AssertUnreadableObstruction("{H}/a/x", "{H}/elsewhere");
    }

    [Fact]
    public void FirstObstruction_ALinkLoopOnTheRootItselfDoesNotFailTheRun()
    {
        // The root is the caller's: a loop on it keeps the root as spelled and the walk goes on.
        using LinkLab lab = LinkLab.With("dir-link {H}/a -> {H}/b; dir-link {H}/b -> {H}/a");

        TreeObstruction? found = TreeLinkWalk.FirstObstruction(lab.Resolve("{O}/x/check.sarif"), lab.Resolve("{H}/a/repo"));

        Assert.Null(found);
    }

    [Fact]
    public void FirstObstruction_ThePathOfTheRootBeingAnAliasStillBoundsTheTreeByTheRealRoot()
    {
        using LinkLab lab = LinkLab.With("dir-link {H}/alias -> {R}; dir-link {R}/artifacts -> {O}");

        TreeObstruction? found = TreeLinkWalk.FirstObstruction(lab.Resolve("{H}/alias/artifacts/sy11a-docs/check.sarif"), lab.Resolve("{H}/alias"));

        _ = Assert.NotNull(found);
        Assert.Equal(lab.Resolve("{R}/artifacts"), found.Value.Path);
        Assert.Equal(lab.Resolve("{H}/alias/artifacts"), found.Value.Spelled);
        Assert.Equal(lab.Resolve("{H}/alias/artifacts (resolves to {R}/artifacts)"), found.Value.Named);
    }

    [Fact]
    public void Named_IsThePathAloneWhenTheSpellingIsTheRealPath()
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/artifacts -> {O}");

        TreeObstruction? found = TreeLinkWalk.FirstObstruction(lab.Resolve("{R}/artifacts/x.sarif"), lab.Resolve("{R}"));

        _ = Assert.NotNull(found);
        Assert.Equal(lab.Resolve("{R}/artifacts"), found.Value.Named);
    }

    [Fact]
    public void FirstObstruction_OnLinuxAPathSpelledInAnotherCaseIsAnotherPathOutsideTheRoot()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "case-sensitive path names are Linux behaviour; Windows and macOS compare names without case");
        using LinkLab lab = LinkLab.With("dir-link {R}/artifacts -> {O}");
        string root = lab.Resolve("{R}");
        string swapped = string.Concat(root.Select(c => char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)));
        Assert.SkipWhen(string.Equals(swapped, root, StringComparison.Ordinal) || Directory.Exists(swapped), "the root path has no letters to change case in, or its other spelling exists");

        Assert.Null(TreeLinkWalk.FirstObstruction(Path.Combine(swapped, "artifacts", "check.sarif"), root));
    }

    [Fact]
    public void OnWindowsARootedTargetWithoutADriveIsTakenOnTheDriveOfTheLink()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "a target rooted without a drive is Windows");
        using LinkLab lab = LinkLab.With("dir-link {R}/artifacts -> {O}");
        string root = lab.Resolve("{R}");
        string withoutDrive = root[Path.GetPathRoot(root)!.Length..];
        TestLinks.Dir(lab.Resolve("{H}/rooted"), @"\" + withoutDrive);

        TreeObstruction? found = TreeLinkWalk.FirstObstruction(lab.Resolve("{H}/rooted/artifacts/x.sarif"), root);

        _ = Assert.NotNull(found);
        Assert.Equal(lab.Resolve("{R}/artifacts"), found.Value.Path);
    }
}
