using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1417: the one read of a gate-verified file (SingleNameFile.Hash) - opened without following a link at its name, its link
/// count and its SHA-256 from the same descriptor. A regular file with one name is hashed; a name absent from its directory is
/// NotFound, a directory gone on the way Missing; a symbolic link at the name, dangling or not, is the link answer and its
/// target is never hashed; a file with a second name is refused with its link count. HashBelow (the review's m2) walks from a
/// root without following a link on the way, and a path not below the root is Missing.
/// </summary>
public sealed class SingleNameFileTests : IDisposable
{
    private const string AbcSha256 = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-single-name-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void ARegularFileWithOneName_IsHashedFromItsBytes()
    {
        string path = WriteAbc("abc.txt");

        SingleNameFileHash read = SingleNameFile.Hash(path);

        Assert.Equal(SingleNameFileKind.Hashed, read.Kind);
        Assert.Equal(AbcSha256, read.Sha256);
        Assert.Equal(1u, read.Names);
    }

    // The name's absence in a directory that is there (ENOENT at the file's own open) is NotFound, the one answer an optional
    // gate file may be skipped on (#1417, the review's MAJOR 1).
    [Fact]
    public void AnAbsentNameInARealDirectory_IsNotFound()
    {
        SingleNameFileHash read = SingleNameFile.Hash(Path.Combine(_root, "missing.txt"));

        Assert.Equal(SingleNameFileKind.NotFound, read.Kind);
        Assert.Null(read.Sha256);
    }

    // A directory gone on the way is not the name's absence: Missing, never NotFound.
    [Fact]
    public void AMissingDirectoryOnTheWay_StaysMissing()
    {
        RequireLinux();

        SingleNameFileHash read = SingleNameFile.Hash(Path.Combine(_root, "gone", "missing.txt"));

        Assert.Equal(SingleNameFileKind.Missing, read.Kind);
        Assert.Null(read.Sha256);
    }

    // A dangling link at the name is the link answer, not NotFound: an optional file is never skipped on it.
    [Fact]
    public void ADanglingSymbolicLinkAtTheName_IsTheLinkAnswer()
    {
        RequireLinux();
        string link = Path.Combine(_root, "dangling.txt");
        _ = File.CreateSymbolicLink(link, Path.Combine(_root, "nowhere.txt"));

        Assert.Equal(SingleNameFileKind.Link, SingleNameFile.Hash(link).Kind);
    }

    [Fact]
    public void ASymbolicLinkToAFileWithTheSameBytes_IsTheLinkAnswerAndItsTargetIsNotHashed()
    {
        RequireLinux();
        string target = WriteAbc("target.txt");
        string link = Path.Combine(_root, "link.txt");
        _ = File.CreateSymbolicLink(link, target);

        SingleNameFileHash read = SingleNameFile.Hash(link);

        Assert.Equal(SingleNameFileKind.Link, read.Kind);
        Assert.Null(read.Sha256);
        Assert.Equal(SingleNameFileKind.Hashed, SingleNameFile.Hash(target).Kind);
    }

    [Fact]
    public void AFileWithASecondName_IsRefusedWithItsLinkCountAndNoHash()
    {
        RequireLinux();
        string path = WriteAbc("abc.txt");
        string elsewhere = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        _ = File.CreateHardLink(Path.Combine(elsewhere, "hl.txt"), path);

        SingleNameFileHash read = SingleNameFile.Hash(path);

        Assert.Equal(SingleNameFileKind.SecondName, read.Kind);
        Assert.Equal(2u, read.Names);
        Assert.Null(read.Sha256);
    }

    // #1417, the review's m2: HashBelow walks every directory below the root without following a link.
    [Fact]
    public void AFileBelowTheRootThroughARealChain_IsHashed()
    {
        string path = WriteAbc(Path.Combine("a", "b", "abc.txt"));

        SingleNameFileHash read = SingleNameFile.HashBelow(path, _root);

        Assert.Equal(SingleNameFileKind.Hashed, read.Kind);
        Assert.Equal(AbcSha256, read.Sha256);
        Assert.Equal(1u, read.Names);
    }

    // A link at the first directory below the root, and one at the file's own directory: the link answer, the real file
    // behind it never hashed through it.
    [Theory]
    [InlineData("linked", "linked/b/abc.txt")]
    [InlineData("a/linked", "a/linked/abc.txt")]
    public void ADirectoryOnTheWayBelowTheRootThatIsALink_IsTheLinkAnswer(string linkRelative, string fileRelative)
    {
        RequireLinux();
        string real = Directory.CreateDirectory(Path.Combine(_root, "real")).FullName;
        string link = Path.Combine(_root, linkRelative);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        _ = Directory.CreateSymbolicLink(link, real);
        string path = WriteAbc(fileRelative);
        Assert.Equal(SingleNameFileKind.Hashed, SingleNameFile.Hash(path).Kind);

        SingleNameFileHash read = SingleNameFile.HashBelow(path, _root);

        Assert.Equal(SingleNameFileKind.Link, read.Kind);
        Assert.Null(read.Sha256);
    }

    // A path not spelled strictly below the root - a sibling whose name only starts with the root's, the root itself, a
    // path that climbs out with ".." - is the missing answer, never hashed.
    [Theory]
    [InlineData("packages2/abc.txt")]
    [InlineData("other/abc.txt")]
    [InlineData("packages/../other/abc.txt")]
    public void APathOutsideTheRoot_IsMissing(string relative)
    {
        RequireLinux();
        string root = Directory.CreateDirectory(Path.Combine(_root, "packages")).FullName;
        _ = WriteAbc(Path.Combine("packages2", "abc.txt"));
        _ = WriteAbc(Path.Combine("other", "abc.txt"));

        SingleNameFileHash read = SingleNameFile.HashBelow(Path.Combine(_root, relative), root);

        Assert.Equal(SingleNameFileKind.Missing, read.Kind);
        Assert.Null(read.Sha256);
    }

    [Fact]
    public void TheRootItself_IsMissing()
    {
        RequireLinux();

        Assert.Equal(SingleNameFileKind.Missing, SingleNameFile.HashBelow(_root, _root).Kind);
    }

    // A directory missing on the way and a file standing where a directory is expected are Missing (not a link, not the
    // name's absence); the name absent from a real directory below the root is NotFound.
    [Fact]
    public void AWayThatIsNotThereOrNotADirectory_IsMissingAndAnAbsentNameNotFound()
    {
        RequireLinux();
        _ = WriteAbc("file");
        _ = Directory.CreateDirectory(Path.Combine(_root, "a"));

        Assert.Equal(SingleNameFileKind.Missing, SingleNameFile.HashBelow(Path.Combine(_root, "gone", "abc.txt"), _root).Kind);
        Assert.Equal(SingleNameFileKind.Missing, SingleNameFile.HashBelow(Path.Combine(_root, "file", "abc.txt"), _root).Kind);
        Assert.Equal(SingleNameFileKind.NotFound, SingleNameFile.HashBelow(Path.Combine(_root, "a", "abc.txt"), _root).Kind);
    }

    private static void RequireLinux() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the no-follow single-name read is Linux only");

    private string WriteAbc(string name)
    {
        string path = Path.Combine(_root, name.Replace('/', Path.DirectorySeparatorChar));
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, "abc"u8.ToArray());
        return path;
    }
}
