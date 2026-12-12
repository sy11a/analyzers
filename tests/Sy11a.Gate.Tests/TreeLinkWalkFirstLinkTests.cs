using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The walk over the segments of a tracked path that finds the first symbolic link on the way (case 0009 R-005, #781): the checkout is untrusted,
/// so a read from the working tree must never follow a link out of the repository. Real file system. Each row of the table is a scenario
/// (see <see cref="LinkLab"/>), a root, a tracked path and the first link on the way.
/// </summary>
public sealed class TreeLinkWalkFirstLinkTests
{
    [Theory]
    // FirstLink_APathWithoutALinkHasNone
    [InlineData("make {R}/docs/guide/page.md", "{R}", "docs/guide/page.md", null)]
    [InlineData("make {R}/docs/guide/page.md", "{R}", "docs//guide/page.md", null)]
    [InlineData("make {R}/docs/guide/page.md", "{R}", "", null)]
    // FirstLink_ADotOrDotDotSegmentEndsTheWalkAtThePathWalkedSoFar
    [InlineData("make {R}/docs/guide/page.md", "{R}", "./docs/guide/page.md", "{R}")]
    [InlineData("make {R}/docs/guide/page.md", "{R}", "docs/./guide/page.md", "{R}/docs")]
    [InlineData("make {R}/docs/guide/page.md", "{R}", "docs/guide/./page.md", "{R}/docs/guide")]
    [InlineData("make {R}/docs/guide/page.md", "{R}", "../page.md", "{R}")]
    [InlineData("make {R}/docs/guide/page.md", "{R}", "docs/../page.md", "{R}/docs")]
    [InlineData("make {R}/docs/guide/page.md", "{R}", "docs/guide/..", "{R}/docs/guide")]
    // FirstLink_ALinkAtTheFileIsFoundWhetherItsTargetIsThereOrNot
    [InlineData("make {R}/docs/other.md; make {O}/secret.txt; file-link {R}/docs/page.md -> {O}/secret.txt", "{R}", "docs/page.md", "{R}/docs/page.md")]
    [InlineData("make {R}/docs/other.md; file-link {R}/docs/page.md -> {O}/secret.txt", "{R}", "docs/page.md", "{R}/docs/page.md")]
    // FirstLink_ALinkAtAParentIsFoundWhetherItsTargetIsThereOrNot
    [InlineData("make {O}/dir/deeper/page.md; dir-link {R}/docs -> {O}/dir", "{R}", "docs/deeper/page.md", "{R}/docs")]
    [InlineData("dir-link {R}/docs -> {O}/dir", "{R}", "docs/deeper/page.md", "{R}/docs")]
    // FirstLink_TheFirstLinkFromTheRootDownIsTheOneReported
    [InlineData("make {O}/inner/keep.txt; file-link {O}/inner/page.md -> {O}/inner/keep.txt; dir-link {R}/docs -> {O}", "{R}", "docs/inner/page.md", "{R}/docs")]
    // FirstLink_AMissingSegmentStopsTheWalk
    [InlineData("dir-link {R}/elsewhere -> {O}; make {R}/plain.md", "{R}", "missing/deeper/page.md", null)]
    [InlineData("dir-link {R}/elsewhere -> {O}; make {R}/plain.md", "{R}", "missing/elsewhere/page.md", null)]
    [InlineData("dir-link {R}/elsewhere -> {O}; make {R}/plain.md", "{R}", "plain.md/below/page.md", null)]
    // FirstLink_TheRootItselfBeingALinkIsNotAFinding
    [InlineData("make {O}/docs/page.md; dir-link {H}/checkout -> {O}", "{H}/checkout", "docs/page.md", null)]
    public void FirstLink_ScenariosOfALinkOnTheWay(string scenario, string root, string relativePath, string? expected)
        => LinkLab.CheckFirstLink(scenario, root, relativePath, expected);

    [Fact]
    public void FirstLink_TheGitIndexSeparatorAndTheSystemSeparatorBothSplitThePath()
    {
        using LinkLab lab = LinkLab.With("make {O}/page.md; dir-link {R}/docs -> {O}");

        Assert.Equal(lab.Resolve("{R}/docs"), TreeLinkWalk.FirstLink(lab.Resolve("{R}"), "docs/page.md"));
        Assert.Equal(lab.Resolve("{R}/docs"), TreeLinkWalk.FirstLink(lab.Resolve("{R}"), "docs" + Path.DirectorySeparatorChar + "page.md"));
    }

    [Fact]
    public void ANullArgumentIsRefused()
    {
        _ = Assert.Throws<ArgumentNullException>(() => TreeLinkWalk.FirstLink(null!, "a"));
        _ = Assert.Throws<ArgumentNullException>(() => TreeLinkWalk.FirstLink("a", null!));
    }
}
