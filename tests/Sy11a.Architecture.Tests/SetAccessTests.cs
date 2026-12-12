using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// <c>SetAccess</c>: what a set allows and what its deny entries match, for one <c>UsedSymbol</c>.
/// </summary>
public sealed class SetAccessTests
{
    private static readonly UsedSymbol _fileExists = new("System.IO", "M:System.IO.File.Exists(System.String)", ["T:System.IO.File"]);

    private static NamespacePattern? Pattern(string id)
        => NamespacePattern.TryParse(id[2..], out NamespacePattern? pattern) ? pattern : null;

    private static ManifestSet PackagedSet(string name)
    {
        Assert.True(ManifestParser.TryGetPackagedSet(name, out ManifestSet? set));
        return Assert.IsType<ManifestSet>(set);
    }

    [Theory]
    [InlineData("N:System.IO", "System.IO", true)]
    [InlineData("N:System.IO", "System.IO.Compression", false)]
    [InlineData("N:System.IO", "System", false)]
    [InlineData("N:System.IO.*", "System.IO", true)]
    [InlineData("N:System.IO.*", "System.IO.Compression", true)]
    [InlineData("N:System.IO.*", "System.IO.Compression.Brotli", true)]
    [InlineData("N:System.IO.*", "System.IOX", false)]
    [InlineData("N:System.IO.*", "System", false)]
    public void DenyMatches_AnNEntryIsAPatternOverTheTargetNamespace(string id, string targetNamespace, bool expected)
    {
        UsedSymbol used = new(targetNamespace, "T:" + targetNamespace + ".Thing", ["T:" + targetNamespace + ".Thing"]);

        Assert.Equal(expected, SetAccess.DenyMatches(id, Pattern(id), used));
    }

    [Fact]
    public void DenyMatches_ATEntryMatchesTheUsedSymbolAndEveryTypeThatContainsIt()
    {
        UsedSymbol method = new("Acme", "M:Acme.Outer.Inner.Go", ["T:Acme.Outer.Inner", "T:Acme.Outer"]);
        UsedSymbol sibling = new("Acme", "M:Acme.Other.Go", ["T:Acme.Other"]);

        Assert.True(SetAccess.DenyMatches("T:Acme.Outer.Inner", pattern: null, method));
        Assert.True(SetAccess.DenyMatches("T:Acme.Outer", pattern: null, method));
        Assert.False(SetAccess.DenyMatches("T:Acme.Outer", pattern: null, sibling));
        Assert.False(SetAccess.DenyMatches("T:Acme.Outer.Inner", pattern: null, sibling));
    }

    [Fact]
    public void DenyMatches_ATEntryIsNotMatchedByDocumentationIdEquality()
    {
        // The symbol's own documentation ID equals the entry, but its containing type ids do not list it.
        UsedSymbol onlyById = new("Acme", "T:Acme.Secret", []);

        Assert.False(SetAccess.DenyMatches("T:Acme.Secret", pattern: null, onlyById));
    }

    [Theory]
    [InlineData("M:System.IO.File.Exists(System.String)", true)]
    [InlineData("M:System.IO.File.Exists(System.Int32)", false)]
    [InlineData("M:System.IO.File.Exists", false)]
    [InlineData("P:System.IO.File.Exists(System.String)", false)]
    public void DenyMatches_AnMEntryMatchesTheDocumentationIdOnly(string id, bool expected)
        => Assert.Equal(expected, SetAccess.DenyMatches(id, pattern: null, _fileExists));

    [Theory]
    [InlineData("P:System.DateTime.Now", true)]
    [InlineData("P:System.DateTime.UtcNow", false)]
    [InlineData("F:System.DateTime.Now", false)]
    public void DenyMatches_APEntryMatchesTheDocumentationIdOnly(string id, bool expected)
    {
        UsedSymbol property = new("System", "P:System.DateTime.Now", ["T:System.DateTime"]);

        Assert.Equal(expected, SetAccess.DenyMatches(id, pattern: null, property));
    }

    [Fact]
    public void DenyMatches_AMemberEntryDoesNotMatchBecauseTheContainingTypeIsListed()
        => Assert.False(SetAccess.DenyMatches("M:System.IO.File.Delete(System.String)", pattern: null, _fileExists));

    [Fact]
    public void DenyMatches_ANullIdMatchesNothing()
        => Assert.False(SetAccess.DenyMatches(null!, pattern: null, _fileExists));

    [Fact]
    public void SetDeniesMatch_ReadsTheNamespaceTypeAndMemberEntriesOfASet()
    {
        ManifestSet set = new("custom", [], ["N:Acme.Hidden.*", "T:Acme.Db.Secret", "M:Acme.Db.Gate.Open(System.Int32)"]);

        Assert.True(SetAccess.SetDeniesMatch(set, new UsedSymbol("Acme.Hidden.Deep", "T:Acme.Hidden.Deep.X", ["T:Acme.Hidden.Deep.X"])));
        Assert.True(SetAccess.SetDeniesMatch(set, new UsedSymbol("Acme.Db", "M:Acme.Db.Secret.Go", ["T:Acme.Db.Secret"])));
        Assert.True(SetAccess.SetDeniesMatch(set, new UsedSymbol("Acme.Db", "M:Acme.Db.Gate.Open(System.Int32)", ["T:Acme.Db.Gate"])));
        Assert.False(SetAccess.SetDeniesMatch(set, new UsedSymbol("Acme.Db", "M:Acme.Db.Gate.Close", ["T:Acme.Db.Gate"])));
        Assert.False(SetAccess.SetDeniesMatch(set, new UsedSymbol("Acme.Visible", "T:Acme.Visible.X", ["T:Acme.Visible.X"])));
    }

    [Fact]
    public void SetDeniesMatch_FindsTheDeniedMembersOfThePackagedCoreSet()
    {
        ManifestSet core = PackagedSet(ManifestParser.CorePackagedSet);

        Assert.True(SetAccess.SetDeniesMatch(core, new UsedSymbol("System", "P:System.DateTime.Now", ["T:System.DateTime"])));
        Assert.True(SetAccess.SetDeniesMatch(core, new UsedSymbol("System", "M:System.Console.WriteLine(System.String)", ["T:System.Console"])));
        Assert.False(SetAccess.SetDeniesMatch(core, new UsedSymbol("System", "P:System.DateTime.Today", ["T:System.DateTime"])));
        Assert.False(SetAccess.SetDeniesMatch(core, new UsedSymbol("System.Linq", "M:System.Linq.Enumerable.Count``1(System.Collections.Generic.IEnumerable{``0})", ["T:System.Linq.Enumerable"])));
    }

    [Fact]
    public void SetAllows_ANamespaceEntryAllowsTheTargetNamespace()
    {
        ManifestSet set = new("custom", [new ManifestAllowEntry("N:Acme.Db", Pattern("N:Acme.Db")), new ManifestAllowEntry("N:Acme.Sub.*", Pattern("N:Acme.Sub.*"))], []);

        Assert.True(SetAccess.SetAllows(set, new UsedSymbol("Acme.Db", "T:Acme.Db.X", ["T:Acme.Db.X"])));
        Assert.True(SetAccess.SetAllows(set, new UsedSymbol("Acme.Sub.Deep", "T:Acme.Sub.Deep.X", ["T:Acme.Sub.Deep.X"])));
        Assert.False(SetAccess.SetAllows(set, new UsedSymbol("Acme.Db.Child", "T:Acme.Db.Child.X", ["T:Acme.Db.Child.X"])));
        Assert.False(SetAccess.SetAllows(set, new UsedSymbol("Acme.Other", "T:Acme.Other.X", ["T:Acme.Other.X"])));
    }

    [Fact]
    public void SetAllows_ATypeEntryAllowsASymbolOfThatTypeWhateverItsNamespace()
    {
        ManifestSet set = new("custom", [new ManifestAllowEntry("T:Acme.Ext.Context", pattern: null)], []);

        Assert.True(SetAccess.SetAllows(set, new UsedSymbol("Acme.Ext", "T:Acme.Ext.Context", ["T:Acme.Ext.Context"])));
        Assert.True(SetAccess.SetAllows(set, new UsedSymbol("Acme.Ext", "M:Acme.Ext.Context.Save", ["T:Acme.Ext.Context"])));
        Assert.True(SetAccess.SetAllows(set, new UsedSymbol("Acme.Ext", "T:Acme.Ext.Context.Nested", ["T:Acme.Ext.Context.Nested", "T:Acme.Ext.Context"])));
        Assert.False(SetAccess.SetAllows(set, new UsedSymbol("Acme.Ext", "T:Acme.Ext.Other", ["T:Acme.Ext.Other"])));
    }

    [Fact]
    public void SetAllows_PackagedSetsAllowTheirNamespaces_AndHostIsASupersetOfCore()
    {
        ManifestSet core = PackagedSet(ManifestParser.CorePackagedSet);
        ManifestSet host = PackagedSet(ManifestParser.HostPackagedSet);
        UsedSymbol linq = new("System.Linq", "T:System.Linq.Enumerable", ["T:System.Linq.Enumerable"]);
        UsedSymbol compression = new("System.IO.Compression", "T:System.IO.Compression.ZipFile", ["T:System.IO.Compression.ZipFile"]);

        Assert.True(SetAccess.SetAllows(core, linq));
        Assert.True(SetAccess.SetAllows(host, linq));
        Assert.False(SetAccess.SetAllows(core, _fileExists));
        Assert.True(SetAccess.SetAllows(host, _fileExists));
        Assert.False(SetAccess.SetAllows(core, compression));
        Assert.True(SetAccess.SetAllows(host, compression));
    }

    [Fact]
    public void SetAccess_RejectsNullArguments()
    {
        ManifestSet set = new("custom", [], []);

        _ = Assert.Throws<ArgumentNullException>(() => SetAccess.SetAllows(null!, _fileExists));
        _ = Assert.Throws<ArgumentNullException>(() => SetAccess.SetAllows(set, null!));
        _ = Assert.Throws<ArgumentNullException>(() => SetAccess.SetDeniesMatch(null!, _fileExists));
        _ = Assert.Throws<ArgumentNullException>(() => SetAccess.SetDeniesMatch(set, null!));
    }
}
