using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// SYA1004 (#1245): the repository paths <c>RepositoryReadScan.Reads</c> finds in parsed sources, and which of them
/// <c>RepositoryPathTarget.IsFileRead</c> keeps as a read of a file (the reads the rule reports when the project does not
/// declare them). The repository root is an empty temporary directory, so no path is on disk and the file-or-directory
/// decision is made by the name alone. Each row names the pattern the read builds and the expression it sits at.
/// </summary>
public sealed class RepositoryReadScanTests : IDisposable
{
    // A file-level name that holds the repository root, for the rows that build from `root`.
    private const string RootField = "    private static readonly string root = RepositoryRoot.Find();\n";

    // The method the rows of evidence by type read through, private and public.
    private const string ReadOfA = "    private static string Read(string repositoryRoot) => Path.Combine(repositoryRoot, \"docs\", \"guide.md\");\n";

    private const string PublicReadOfA = "    public static string Read(string repositoryRoot) => Path.Combine(repositoryRoot, \"docs\", \"guide.md\");\n";

    private readonly TempDirectory _repository = new();

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Source(string members) => "using System.IO;\n\nnamespace Fix;\n\npublic static class Reads\n{\n" + members + "}\n";

    private static string Expression(string members, string expression)
        => Source(members + "    public static object Run(string name, string temp) => " + expression + ";\n");

    // The types of a source file in the namespace `Fix`.
    private static string Types(string types) => "using System.IO;\n\nnamespace Fix;\n\n" + types;

    // The patterns of the reads of a file, in source order.
    private List<string> ReportedPatterns(string source)
    {
        List<string> patterns = [];
        foreach ((string pattern, _) in Reported(source))
        {
            patterns.Add(pattern);
        }

        return patterns;
    }

    private List<RepositoryRead> Scan(params string[] sources)
    {
        List<SyntaxTree> trees = [];
        for (int index = 0; index < sources.Length; index++)
        {
            string path = _repository.Combine("Reads.Tests", string.Create(CultureInfo.InvariantCulture, $"Reads{index}.cs"));
            trees.Add(CSharpSyntaxTree.ParseText(sources[index], path: path, cancellationToken: Token));
        }

        return RepositoryReadScan.Reads(trees, _repository.Path, Token);
    }

    // The reads of a file: the pattern each builds and the text of the expression it is built by.
    private List<(string Pattern, string Anchor)> Reported(params string[] sources)
    {
        List<(string Pattern, string Anchor)> reported = [];
        foreach (RepositoryRead read in Scan(sources))
        {
            if (RepositoryPathTarget.IsFileRead(read.Path, _repository.Path))
            {
                reported.Add((string.Join('/', read.Path.Segments), read.Node.ToString()));
            }
        }

        return reported;
    }

    private void AssertReported(string source, string pattern, string anchor)
    {
        (string readPattern, string readAnchor) = Assert.Single(Reported(source));
        Assert.Equal(pattern, readPattern);
        Assert.Equal(anchor, readAnchor);
    }

    // Item 1: a parameter holds the repository root when every caller passes it the same one: positionally, by name, through
    // a second method that passes its own parameter on, and at two calls that agree.
    [Theory]
    [InlineData(
        "    public static void Run() => Read(RepositoryRoot.Find());\n",
        "Path.Combine(repositoryRoot, \"docs\", \"guide.md\")")]
    [InlineData(
        "    public static void Run() => Read(repositoryRoot: RepositoryRoot.Find());\n",
        "Path.Combine(repositoryRoot, \"docs\", \"guide.md\")")]
    [InlineData(
        "    public static void Run()\n    {\n        Read(RepositoryRoot.Find());\n        Read(RepositoryRoot.Find());\n    }\n",
        "Path.Combine(repositoryRoot, \"docs\", \"guide.md\")")]
    [InlineData(
        "    public static void Run() => Outer(RepositoryRoot.Find());\n    private static void Outer(string root) => Read(root);\n",
        "Path.Combine(repositoryRoot, \"docs\", \"guide.md\")")]
    public void ARootParameter_EveryCallerPassesTheRepositoryRootTo_IsARead(string callers, string anchor)
    {
        string source = Source(callers + "    private static string Read(string repositoryRoot) => Path.Combine(repositoryRoot, \"docs\", \"guide.md\");\n");

        AssertReported(source, "docs/guide.md", anchor);
    }

    // Item 1: a fixture root at one call, no call at all, a call that leaves the parameter to its default, a named argument
    // of a fixture, and two calls that pass different repository paths: the parameter holds no repository path.
    [Theory]
    [InlineData("    public static void Run(string temp)\n    {\n        Read(RepositoryRoot.Find());\n        Read(temp);\n    }\n")]
    [InlineData("")]
    [InlineData("    public static void Run() => Read();\n")]
    [InlineData("    public static void Run(string temp) => Read(repositoryRoot: temp);\n")]
    [InlineData("    public static void Run()\n    {\n        Read(RepositoryRoot.Find());\n        Read(Path.Combine(RepositoryRoot.Find(), \"src\"));\n    }\n")]
    public void ARootParameter_NotEveryCallerAgreesOn_IsNoRead(string callers)
    {
        string source = Source(callers + "    private static string Read(string repositoryRoot = \"\") => Path.Combine(repositoryRoot, \"docs\", \"guide.md\");\n");

        Assert.Empty(Reported(source));
    }

    // Item 2: a path combined from a combined path, inline or through a local that holds it, is one read of the whole path
    // at the outermost combination (the inner `docs` is a directory, no read of a file).
    [Theory]
    [InlineData(
        "    public static string Run() => Path.Combine(Path.Combine(RepositoryRoot.Find(), \"docs\"), \"guide.md\");\n",
        "Path.Combine(Path.Combine(RepositoryRoot.Find(), \"docs\"), \"guide.md\")")]
    [InlineData(
        "    public static string Run()\n    {\n        string root = RepositoryRoot.Find();\n        string dir = Path.Combine(root, \"docs\");\n        return Path.Combine(dir, \"guide.md\");\n    }\n",
        "Path.Combine(dir, \"guide.md\")")]
    public void ANestedOrAliasedCombination_IsAReadOfTheWholePath(string members, string anchor)
        => AssertReported(Source(members), "docs/guide.md", anchor);

    // Item 2: a local of the same name in another member holds a temporary path: the name is the local of its own member.
    [Theory]
    [InlineData("Path.Combine(temp, \"docs\")")]
    [InlineData("Path.GetTempPath()")]
    public void ASameNamedLocalOfAnotherMember_HoldingATemporaryPath_IsNoRead(string value)
    {
        string source = Source(
            "    public static string First()\n    {\n        string dir = Path.Combine(RepositoryRoot.Find(), \"docs\");\n        return dir;\n    }\n"
            + "    public static string Second(string temp)\n    {\n        string dir = " + value + ";\n        return Path.Combine(dir, \"guide.md\");\n    }\n");

        Assert.Empty(Reported(source));
    }

    // Item 3: `Path.Join` builds a path like `Path.Combine`.
    [Theory]
    [InlineData("Path.Join(RepositoryRoot.Find(), \"docs\", \"guide.md\")")]
    [InlineData("System.IO.Path.Join(RepositoryRoot.Find(), \"docs\", \"guide.md\")")]
    public void APathJoin_FromTheRepositoryRoot_IsARead(string expression)
        => AssertReported(Expression(string.Empty, expression), "docs/guide.md", expression);

    // Item 3: a `Join` of another type (or of `string`) builds no path; nor does a `Path.Join` from a temporary path.
    [Theory]
    [InlineData("Other.Join(RepositoryRoot.Find(), \"docs\", \"guide.md\")")]
    [InlineData("string.Join(\"/\", RepositoryRoot.Find(), \"docs\", \"guide.md\")")]
    [InlineData("Path.Join(temp, \"docs\", \"guide.md\")")]
    public void AJoinOfAnotherTypeOrRoot_IsNoRead(string expression)
        => Assert.Empty(Reported(Expression(string.Empty, expression)));

    // Item 4: an interpolated string that starts with the repository root and goes on with a separator.
    [Theory]
    [InlineData("", "$\"{RepositoryRoot.Find()}/docs/guide.md\"")]
    [InlineData("", "$\"{RepositoryRoot.Find()}{Path.DirectorySeparatorChar}docs{Path.DirectorySeparatorChar}guide.md\"")]
    [InlineData(RootField, "$\"{root}/docs/guide.md\"")]
    public void AnInterpolation_StartingWithTheRootAndASeparator_IsARead(string members, string expression)
        => AssertReported(Expression(members, expression), "docs/guide.md", expression);

    // Item 4: an interpolation that goes on without a separator is text about the path; one that does not start with the
    // root is no path under it.
    [Theory]
    [InlineData("$\"{root}: x.md\"")]
    [InlineData("$\"x {root}/a.md\"")]
    [InlineData("$\"{temp}/docs/guide.md\"")]
    public void AnInterpolation_NotStartingWithTheRootAndASeparator_IsNoRead(string expression)
        => Assert.Empty(Reported(Expression(RootField, expression)));

    // Item 5: a concatenation that starts with the repository root and goes on with a separator, reported once at the
    // outermost `+`.
    [Theory]
    [InlineData("", "RepositoryRoot.Find() + \"/docs/guide.md\"")]
    [InlineData(RootField, "root + \"/docs/\" + \"guide.md\"")]
    [InlineData(RootField, "root + Path.DirectorySeparatorChar + \"docs\" + Path.DirectorySeparatorChar + \"guide.md\"")]
    public void AConcatenation_StartingWithTheRootAndASeparator_IsARead(string members, string expression)
        => AssertReported(Expression(members, expression), "docs/guide.md", expression);

    // Item 5: a concatenation that does not start with the root, or goes on with a name the rule cannot spell.
    [Theory]
    [InlineData("\"x\" + root + \"/a.md\"")]
    [InlineData("root + name")]
    [InlineData("root + \".md\"")]
    public void AConcatenation_NotStartingWithTheRootAndASeparator_IsNoRead(string expression)
        => Assert.Empty(Reported(Expression(RootField, expression)));

    // Item 6: a `const string` of the file spells its value, separators included.
    [Theory]
    [InlineData("    private const string P = \"docs/guide.md\";\n", "Path.Combine(RepositoryRoot.Find(), P)")]
    [InlineData("    private const string Dir = \"docs\";\n    private const string Name = \"guide.md\";\n", "Path.Combine(RepositoryRoot.Find(), Dir, Name)")]
    public void AConstSegment_IsReadAsItsValue(string members, string expression)
        => AssertReported(Expression(members, expression), "docs/guide.md", expression);

    // Item 6: a field that is no const spells nothing the rule can know: the read is the wildcard alone, whose first segment
    // cannot be located, so it is no read of a file.
    [Theory]
    [InlineData("    private static readonly string P = \"docs/guide.md\";\n")]
    [InlineData("    private static string P = \"docs/guide.md\";\n")]
    public void ANonConstFieldSegment_IsTheWildcard_AndNoReadOfAFile(string members)
    {
        RepositoryRead read = Assert.Single(Scan(Expression(members, "Path.Combine(RepositoryRoot.Find(), P)")));

        Assert.Equal([RepositoryReadPath.Wildcard], read.Path.Segments);
        Assert.False(RepositoryPathTarget.IsFileRead(read.Path, _repository.Path));
    }

    // Item 7: a bare `FindRepositoryRoot()`, and a bare `RepositoryRoot` the file assigns the repository root to.
    [Theory]
    [InlineData("", "Path.Combine(FindRepositoryRoot(), \"docs\", \"guide.md\")")]
    [InlineData("    private static readonly string RepositoryRoot = Support.RepositoryRoot.Find();\n", "Path.Combine(RepositoryRoot, \"docs\", \"guide.md\")")]
    [InlineData("    private static string RepositoryRoot => FindRepositoryRoot();\n", "Path.Combine(RepositoryRoot, \"docs\", \"guide.md\")")]
    public void ABareRootFinderOrABoundRepositoryRoot_IsARead(string members, string expression)
        => AssertReported(Expression(members, expression), "docs/guide.md", expression);

    // Item 7: a finder that takes an argument, a bare `Find()`, and a bare `RepositoryRoot` the file binds to a temporary
    // path or to nothing.
    [Theory]
    [InlineData("", "Path.Combine(FindRepositoryRoot(name), \"docs\", \"guide.md\")")]
    [InlineData("", "Path.Combine(Find(), \"docs\", \"guide.md\")")]
    [InlineData("", "Path.Combine(RepositoryRoot, \"docs\", \"guide.md\")")]
    [InlineData("    private static string RepositoryRoot => Path.GetTempPath();\n", "Path.Combine(RepositoryRoot, \"docs\", \"guide.md\")")]
    [InlineData("    private static string RepositoryRoot { get; set; }\n", "Path.Combine(RepositoryRoot, \"docs\", \"guide.md\")")]
    public void AnArgumentFinderOrAnUnboundRepositoryRoot_IsNoRead(string members, string expression)
        => Assert.Empty(Reported(Expression(members, expression)));

    // Parentheses (#1245 follow-up): a parenthesized left operand does not end the concatenation, a parenthesized whole
    // concatenation is read inside its parentheses, and a name holding a path that ends in a separator goes on without one.
    [Theory]
    [InlineData("(root + \"/docs/\") + \"guide.md\"", "(root + \"/docs/\") + \"guide.md\"")]
    [InlineData("((root + \"/docs\") + \"/guide.md\")", "(root + \"/docs\") + \"/guide.md\"")]
    [InlineData("(((root) + \"/docs/\")) + \"guide.md\"", "(((root) + \"/docs/\")) + \"guide.md\"")]
    public void AParenthesizedConcatenation_FromTheRoot_IsAReadOfTheWholePath(string expression, string anchor)
        => AssertReported(Expression(RootField, expression), "docs/guide.md", anchor);

    // A path held by a local that ends in a separator goes on with the next segment.
    [Fact]
    public void ANameHoldingAPathEndingInASeparator_ConcatenatedWithASegment_IsARead()
    {
        string source = Source(
            RootField + "    public static string Run()\n    {\n        string dir = root + \"/docs/\";\n        return dir + \"guide.md\";\n    }\n");

        AssertReported(source, "docs/guide.md", "dir + \"guide.md\"");
    }

    // A parenthesized inner `+` is a piece of the outer one: the scan finds exactly one read, the whole path at the outermost `+`.
    [Fact]
    public void AParenthesizedInnerConcatenation_IsNoReadOfItsOwn()
    {
        RepositoryRead read = Assert.Single(Scan(Expression(RootField, "(root + \"/docs/\") + \"guide.md\"")));

        Assert.Equal(["docs", "guide.md"], read.Path.Segments);
        Assert.Equal("(root + \"/docs/\") + \"guide.md\"", read.Node.ToString());
    }

    // A parenthesized concatenation from no root (a parameter no caller passes the root to, a field of a temporary path), or
    // one from the root that goes on with a name the rule cannot spell: no read of a file.
    [Theory]
    [InlineData(RootField, "(temp + \"/a/\") + \"b.md\"")]
    [InlineData("    private static readonly string x = Path.GetTempPath();\n", "(x + \"/a/\") + \"b.md\"")]
    [InlineData(RootField, "(root + \"/docs\") + name")]
    public void AParenthesizedConcatenation_NotFromTheRootOrEndingInAnUnspelledName_IsNoRead(string members, string expression)
        => Assert.Empty(Reported(Expression(members, expression)));

    // A local holding a path with no trailing separator, concatenated with a segment that starts with none: no read.
    [Fact]
    public void ANameHoldingAPathWithoutATrailingSeparator_ConcatenatedWithoutOne_IsNoRead()
    {
        string source = Source(
            RootField + "    public static string Run()\n    {\n        string dir = root + \"/docs\";\n        return dir + \"guide.md\";\n    }\n");

        Assert.Empty(Reported(source));
    }

    // Pinned: `(root + "/docs") + "guide.md"` spells `/docsguide.md` at run time, so the read is the file `docsguide.md`, not
    // `docs/guide.md` (the concatenation adds no separator of its own).
    [Fact]
    public void AParenthesizedConcatenation_WithNoSeparatorBetweenItsPieces_IsTheJoinedName()
        => AssertReported(Expression(RootField, "(root + \"/docs\") + \"guide.md\""), "docsguide.md", "(root + \"/docs\") + \"guide.md\"");

    // Evidence by type: an unqualified call in the declaring type, a static call `A.Read` from another type, `this.Read`, an unqualified call from a nested type whose own members have no `Read`, and an instance
    // call `x.Read(temp)` beside an unqualified `Read(root)` (pinned: an instance call is no evidence either way).
    [Theory]
    [InlineData("public static class A\n{\n    public static void Run() => Read(RepositoryRoot.Find());\n" + ReadOfA + "}\n")]
    [InlineData("public static class A\n{\n" + PublicReadOfA + "}\n\npublic static class B\n{\n" + RootField + "    public static void Run() => A.Read(root);\n}\n")]
    [InlineData("public sealed class A\n{\n    private readonly string root = RepositoryRoot.Find();\n    public void Run() => this.Read(root);\n    private string Read(string repositoryRoot) => Path.Combine(repositoryRoot, \"docs\", \"guide.md\");\n}\n")]
    [InlineData("public static class Outer\n{\n" + ReadOfA + "    public static class Inner\n    {\n        public static void Run() => Read(RepositoryRoot.Find());\n    }\n}\n")]
    [InlineData("public sealed class A\n{\n" + RootField + "    public void Run(A x, string temp)\n    {\n        Read(root);\n        x.Read(temp);\n    }\n    private string Read(string repositoryRoot) => Path.Combine(repositoryRoot, \"docs\", \"guide.md\");\n}\n")]
    public void ACallTheTypeOfTheMethodIsNamedBy_IsEvidence(string types)
        => AssertReported(Types(types), "docs/guide.md", "Path.Combine(repositoryRoot, \"docs\", \"guide.md\")");

    // A static call through the namespace-qualified type name `Fix.A.Read` goes to A's `Read` like `A.Read` does (the
    // design of `RepositoryMethodIndex`: "a static call, qualified or not").
    [Fact]
    public void AStaticCallThroughTheNamespaceQualifiedTypeName_IsEvidence()
    {
        string source = Types(
            "public static class A\n{\n" + PublicReadOfA + "}\n\n"
            + "public static class B\n{\n    public static void Run() => Fix.A.Read(RepositoryRoot.Find());\n}\n");

        AssertReported(source, "docs/guide.md", "Path.Combine(repositoryRoot, \"docs\", \"guide.md\")");
    }

    // A same-named method of another type shares no calls: A's `Read` is reported, B's own `Read(string p)` called with a
    // temporary path is not.
    [Fact]
    public void ASameNamedMethodOfAnotherType_CalledWithATemporaryPath_IsNoRead_WhileTheRootedOneIs()
    {
        string source = Types(
            "public static class A\n{\n    public static void Run() => Read(RepositoryRoot.Find());\n" + ReadOfA + "}\n\n"
            + "public static class B\n{\n    public static void Run(string temp) => Read(temp);\n"
            + "    private static string Read(string p) => Path.Combine(p, \"docs\", \"other.md\");\n}\n");

        AssertReported(source, "docs/guide.md", "Path.Combine(repositoryRoot, \"docs\", \"guide.md\")");
    }

    // No evidence: an unrelated type's unqualified `Read(root)`, an instance call `x.Read(root)` alone, `base.Read(root)`, two
    // overloads of the same parameter count, and an unqualified call in a nested type that declares its own `Read`.
    [Theory]
    [InlineData("public static class A\n{\n" + PublicReadOfA + "}\n\npublic static class B\n{\n    public static void Run() => Read(RepositoryRoot.Find());\n}\n")]
    [InlineData("public sealed class A\n{\n    public string Read(string repositoryRoot) => Path.Combine(repositoryRoot, \"docs\", \"guide.md\");\n}\n\npublic static class B\n{\n" + RootField + "    public static void Run(A x) => x.Read(root);\n}\n")]
    [InlineData("public class A\n{\n    protected string Read(string repositoryRoot) => Path.Combine(repositoryRoot, \"docs\", \"guide.md\");\n}\n\npublic sealed class B : A\n{\n" + RootField + "    public void Run() => base.Read(root);\n}\n")]
    [InlineData("public static class A\n{\n    public static void Run() => Read(RepositoryRoot.Find());\n" + ReadOfA + "    private static string Read(int count) => Path.Combine(\"x\", \"y.md\");\n}\n")]
    [InlineData("public static class Outer\n{\n" + ReadOfA + "    public static class Inner\n    {\n        public static void Run() => Read(RepositoryRoot.Find());\n        private static void Read(string p)\n        {\n        }\n    }\n}\n")]
    public void ACallThatNamesNoTypeOfTheMethod_IsNoEvidence(string types)
        => Assert.Empty(Reported(Types(types)));

    // Names per type: a nested type sees the outer type's static `Root`, and a field assigned through `this.` in its own type.
    [Theory]
    [InlineData("public static class Outer\n{\n    private static readonly string Root = RepositoryRoot.Find();\n    public static class Inner\n    {\n        public static string Run() => Path.Combine(Root, \"docs\", \"guide.md\");\n    }\n}\n", "Path.Combine(Root, \"docs\", \"guide.md\")")]
    [InlineData("public sealed class A\n{\n    private readonly string root;\n    public A()\n    {\n        this.root = RepositoryRoot.Find();\n    }\n    public string Run() => Path.Combine(root, \"docs\", \"guide.md\");\n}\n", "Path.Combine(root, \"docs\", \"guide.md\")")]
    public void ANameOfAnEnclosingOrTheSameType_IsReadFromIt(string types, string anchor)
        => AssertReported(Types(types), "docs/guide.md", anchor);

    // A's `root` says nothing about B's `root` in the same file: only A's read is reported.
    [Fact]
    public void AFieldOfOneType_DoesNotLeakIntoASameNamedFieldOfAnother()
    {
        string source = Types(
            "public static class A\n{\n" + RootField + "    public static string Run() => Path.Combine(root, \"docs\", \"a.md\");\n}\n\n"
            + "public static class B\n{\n    private static readonly string root = Path.GetTempPath();\n"
            + "    public static string Run() => Path.Combine(root, \"docs\", \"guide.md\");\n}\n");

        AssertReported(source, "docs/a.md", "Path.Combine(root, \"docs\", \"a.md\")");
    }

    // A const of one type is not the const of another: each type's `P` spells its own value.
    [Fact]
    public void AConstOfOneType_IsNotTheSameNamedConstOfAnother()
    {
        string source = Types(
            "public static class A\n{\n    private const string P = \"docs/guide.md\";\n    public static string Run() => Path.Combine(RepositoryRoot.Find(), P);\n}\n\n"
            + "public static class B\n{\n    private const string P = \"other.md\";\n    public static string Run() => Path.Combine(RepositoryRoot.Find(), P);\n}\n");

        Assert.Equal(["docs/guide.md", "other.md"], ReportedPatterns(source));
    }

    // An inner type's own field shadows the outer type's rooted field of the same name, bound or not.
    [Theory]
    [InlineData("        private static string root;\n")]
    [InlineData("        private static string root = Path.GetTempPath();\n")]
    public void AnInnerTypesOwnField_ShadowsTheOuterRootedField(string innerField)
    {
        string source = Types(
            "public static class Outer\n{\n" + RootField + "    public static class Inner\n    {\n" + innerField
            + "        public static string Run() => Path.Combine(root, \"docs\", \"guide.md\");\n    }\n}\n");

        Assert.Empty(Reported(source));
    }
}
