using System.Security.Cryptography;
using System.Text;
using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The profile overlay (0006 step 4 plan item 15): the guard-checked text at global level 150, with `error` demoted to
/// `warning` the way the policy copies are, and the path and SHA-256 the trust map records.
/// </summary>
public sealed class ProfileOverlayWriterTests : IDisposable
{
    private const string Header = "is_global = true\nglobal_level = 150\n";

    private readonly string _tempRoot = Directory.CreateTempSubdirectory("sy11a-overlay-").FullName;

    public void Dispose() => Directory.Delete(_tempRoot, recursive: true);

    [Fact]
    public void TheOverlay_IsWrittenUnderTheProfileFolderWithTheGatesHeader()
    {
        (string path, _) = ProfileOverlayWriter.Write(_tempRoot, "# r\ncsharp_style_var_elsewhere = true\n");

        Assert.Equal(Path.Combine(_tempRoot, "profile", "sy11a.profile.globalconfig"), path);
        Assert.Equal(Header + "# r\ncsharp_style_var_elsewhere = true\n", File.ReadAllText(path));
    }

    // #515 item 5: the overlay is the re-serialised (reason, key, value) lines. Free comments, blank lines, odd
    // whitespace and CRLF endings do not reach it; a reason comment keeps its text.
    [Fact]
    public void TheOverlay_IsReserialisedFromTheParsedLines_SoCommentsAndOddWhitespaceDoNotReachIt()
    {
        const string text = "# a free comment\r\n\r\n   #    why   it is off  \r\n  dotnet_diagnostic.IDE0008.severity   =   none  \r\n\t; stray\r\n\n\nCsharp_Style_Var_Elsewhere\t=\ttrue\r\n# trailing\r\n";

        (string path, _) = ProfileOverlayWriter.Write(_tempRoot, text);

        Assert.Equal(
            Header + "# why   it is off\ndotnet_diagnostic.IDE0008.severity = none\nCsharp_Style_Var_Elsewhere = true\n",
            File.ReadAllText(path));
    }

    [Fact]
    public void ACommentThatIsNotDirectlyAboveALine_IsNotAReason_AndIsDropped()
    {
        (string path, _) = ProfileOverlayWriter.Write(_tempRoot, "# stray\n\ncsharp_style_var_elsewhere = true\n");

        Assert.Equal(Header + "csharp_style_var_elsewhere = true\n", File.ReadAllText(path));
    }

    [Fact]
    public void AnErrorLine_IsDemotedToWarning_AndWarningAndNoneAreKept()
    {
        const string text = "# r\ndotnet_diagnostic.IDE0008.severity = error\n# r\ndotnet_diagnostic.IDE0011.severity = warning\n# r\ndotnet_diagnostic.IDE0161.severity = none\n# r\ndotnet_diagnostic.IDE0007.severity = Error\n";

        (string path, _) = ProfileOverlayWriter.Write(_tempRoot, text);

        Assert.Equal(
            Header + "# r\ndotnet_diagnostic.IDE0008.severity = warning\n# r\ndotnet_diagnostic.IDE0011.severity = warning\n# r\ndotnet_diagnostic.IDE0161.severity = none\n# r\ndotnet_diagnostic.IDE0007.severity = warning\n",
            File.ReadAllText(path));
    }

    [Fact]
    public void ALeadingByteOrderMark_IsStripped()
    {
        (string path, _) = ProfileOverlayWriter.Write(_tempRoot, "\uFEFF# r\ndotnet_diagnostic.IDE0008.severity = none\n");

        byte[] bytes = File.ReadAllBytes(path);
        Assert.Equal((byte)'i', bytes[0]);
        Assert.DoesNotContain('\uFEFF', File.ReadAllText(path));
        Assert.Equal(Header + "# r\ndotnet_diagnostic.IDE0008.severity = none\n", File.ReadAllText(path));
    }

    [Theory]
    [InlineData("# r\ndotnet_diagnostic.IDE0008.severity = error\n")]
    [InlineData("\uFEFF# r\ncsharp_style_var_elsewhere = true\n")]
    [InlineData("# r\ncsharp_style_var_elsewhere = true\n# ünïcödé reason\n")]
    [InlineData("")]
    public void TheHash_IsTheSha256OfTheFileBytes(string text)
    {
        (string path, string hash) = ProfileOverlayWriter.Write(_tempRoot, text);

        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))), hash);
    }

    [Fact]
    public void AnEarlierOverlay_IsReplaced()
    {
        _ = ProfileOverlayWriter.Write(_tempRoot, "# r\ndotnet_diagnostic.IDE0008.severity = none\n" + new string('#', 4096));

        (string path, string hash) = ProfileOverlayWriter.Write(_tempRoot, "csharp_style_var_elsewhere = true\n");

        Assert.Equal(Header + "csharp_style_var_elsewhere = true\n", File.ReadAllText(path));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))), hash);
    }

    // The overlay is UTF-8 without a byte order mark, the bytes File.WriteAllText wrote before the CreateNew path.
    [Fact]
    public void TheBytes_AreUtf8WithoutAByteOrderMark()
    {
        const string text = "# ünïcödé reason\ncsharp_style_var_elsewhere = true\n";

        (string path, string hash) = ProfileOverlayWriter.Write(_tempRoot, text);

        byte[] expected = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(Header + text);
        Assert.Equal(expected, File.ReadAllBytes(path));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(expected)), hash);
    }

    [Fact]
    public void AnEarlierRegularFile_IsReplacedWithTheSameBytesAndHashAFreshWriteGives()
    {
        const string text = "# ünïcödé reason\ndotnet_diagnostic.IDE0008.severity = error\n";
        string fresh = Directory.CreateDirectory(Path.Combine(_tempRoot, "fresh")).FullName;
        (string freshPath, string freshHash) = ProfileOverlayWriter.Write(fresh, text);
        string replaced = Directory.CreateDirectory(Path.Combine(_tempRoot, "replaced")).FullName;
        _ = Directory.CreateDirectory(Path.Combine(replaced, "profile"));
        File.WriteAllText(Path.Combine(replaced, "profile", ProfileOverlayWriter.OverlayFileName), new string('#', 8192));

        (string path, string hash) = ProfileOverlayWriter.Write(replaced, text);

        Assert.Equal(File.ReadAllBytes(freshPath), File.ReadAllBytes(path));
        Assert.Equal(freshHash, hash);
    }

    // A symbolic link at the overlay path is removed, not written through: the link's target keeps its bytes.
    [Fact]
    public void ASymbolicLinkAtTheOverlayPath_IsNotWrittenThrough()
    {
        string target = Path.Combine(_tempRoot, "target.txt");
        File.WriteAllText(target, "untouched");
        _ = Directory.CreateDirectory(Path.Combine(_tempRoot, "profile"));
        string link = Path.Combine(_tempRoot, "profile", ProfileOverlayWriter.OverlayFileName);
        _ = File.CreateSymbolicLink(link, target);

        (string path, _) = ProfileOverlayWriter.Write(_tempRoot, "csharp_style_var_elsewhere = true\n");

        Assert.Equal("untouched", File.ReadAllText(target));
        Assert.Null(new FileInfo(path).LinkTarget);
        Assert.Equal(Header + "csharp_style_var_elsewhere = true\n", File.ReadAllText(path));
    }

    // File.Delete on a directory throws UnauthorizedAccessException on Linux and IOException elsewhere; ProfileOverlayStep
    // turns either into a SY-PROFILE problem.
    [Fact]
    public void ADirectoryAtTheOverlayPath_FailsTheWrite()
    {
        _ = Directory.CreateDirectory(Path.Combine(_tempRoot, "profile", ProfileOverlayWriter.OverlayFileName));

        Exception? thrown = Record.Exception(() => ProfileOverlayWriter.Write(_tempRoot, "csharp_style_var_elsewhere = true\n"));

        Assert.True(thrown is IOException or UnauthorizedAccessException, "expected IOException or UnauthorizedAccessException, got " + thrown?.GetType().Name);
    }
}
