using System.Text;
using Sy11a.Gate.Settings;

namespace Sy11a.Gate.Tests;

public sealed class DiskSettingsRepositoryTests
{
    public static IEnumerable<TheoryDataRow<string, string>> ExistsIsCaseSensitiveOnEverySystemRows()
    {
        return SettingsTestKit.Rows2(
        """
            docs ~> true
            Docs ~> false
            docs/readme.md ~> true
            docs/README.md ~> false
            DOCS/readme.md ~> false
            docs/missing.md ~> false
            docs/readme.md/deeper ~> false
        """);
    }

    [Theory]
    [MemberData(nameof(ExistsIsCaseSensitiveOnEverySystemRows))]
    public void ExistsIsCaseSensitiveOnEverySystem(string path, string expected)
    {
        using TempDirectory root = new();
        _ = root.WriteFile("docs/readme.md", "x");

        Assert.Equal(bool.Parse(expected), new DiskSettingsRepository(root.Path).Exists(path));
    }

    [Fact]
    public void ReadSettingsFile_ReturnsTheTextOrNull()
    {
        using TempDirectory empty = new();
        using TempDirectory filled = new();
        _ = filled.WriteFile(SettingsFile.FileName, "hello");

        Assert.Null(new DiskSettingsRepository(empty.Path).ReadSettingsFile());
        Assert.Equal("hello", new DiskSettingsRepository(filled.Path).ReadSettingsFile());
    }

    [Fact]
    public void ANullRoot_IsRefused()
        => Assert.Throws<ArgumentNullException>(() => new DiskSettingsRepository(null!));

    [Fact]
    public void ADirectoryUnderTheFileName_GivesOneErrorOfTheFile()
    {
        SettingsLoadResult result = SettingsTestKit.LoadFromDisk(root => Directory.CreateDirectory(root.Combine(SettingsFile.FileName)));

        Assert.Equal("$", SettingsTestKit.Paths(result));
    }

    [Fact]
    public void AFileOnDisk_IsRead()
    {
        SettingsLoadResult result = SettingsTestKit.LoadFromDisk(
            root => root.WriteFile(SettingsFile.FileName, SettingsTestKit.Docs("\"strict\": true")));

        Assert.True(result.Settings!.GetBool("strict"));
    }

    [Fact]
    public void NoFileOnDisk_GivesTheDefaults()
    {
        SettingsLoadResult result = SettingsTestKit.LoadFromDisk(_ => { });

        Assert.Empty(result.Settings!.Deviations);
    }

    [Fact]
    public void AWronglyCasedSettingsFileName_IsNotRead()
    {
        SettingsLoadResult result = SettingsTestKit.LoadFromDisk(
            root => root.WriteFile("Sy11a-Analyzers.json", SettingsTestKit.Docs("\"strict\": true")));

        Assert.Empty(result.Settings!.Deviations);
    }

    // The settings file is UTF-8 in every gate (#844): a BOM of another encoding is a settings error naming the encoding.
    public static IEnumerable<TheoryDataRow<string, string>> ABomOfAnotherEncoding_IsASettingsErrorNamingItRows()
    {
        yield return new TheoryDataRow<string, string>("utf-16-le", "UTF-16") { TestDisplayName = "a UTF-16 LE BOM (FF FE) is a settings error naming UTF-16" };
        yield return new TheoryDataRow<string, string>("utf-16-be", "UTF-16") { TestDisplayName = "a UTF-16 BE BOM (FE FF) is a settings error naming UTF-16" };
        yield return new TheoryDataRow<string, string>("utf-32-le", "UTF-32") { TestDisplayName = "a UTF-32 BOM (FF FE 00 00) is a settings error naming UTF-32" };
        yield return new TheoryDataRow<string, string>("utf-32-be", "UTF-32") { TestDisplayName = "a UTF-32 BE BOM (00 00 FE FF) is a settings error naming UTF-32" };
    }

    [Theory]
    [MemberData(nameof(ABomOfAnotherEncoding_IsASettingsErrorNamingItRows))]
    public void ABomOfAnotherEncoding_IsASettingsErrorNamingIt(string encodingName, string name)
    {
        Encoding encoding = EncodingOf(encodingName);
        SettingsLoadResult result = SettingsTestKit.LoadFromDisk(root => WriteSettingsBytes(
            root, [.. encoding.GetPreamble(), .. encoding.GetBytes(SettingsTestKit.Docs("\"strict\": true"))]));

        SettingsTestKit.AssertSingleError(
            result,
            "$",
            "is not UTF-8 (its first bytes are a " + name + " BOM); save it as UTF-8");
    }

    [Fact]
    public void AUtf8Bom_IsStillRead()
    {
        SettingsLoadResult result = SettingsTestKit.LoadFromDisk(root => WriteSettingsBytes(
            root, [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(SettingsTestKit.Docs("\"strict\": true"))]));

        Assert.True(result.Settings!.GetBool("strict"));
    }

    private static Encoding EncodingOf(string name)
    {
        return name switch
        {
            "utf-16-le" => Encoding.Unicode,
            "utf-16-be" => Encoding.BigEndianUnicode,
            "utf-32-le" => Encoding.UTF32,
            "utf-32-be" => new UTF32Encoding(bigEndian: true, byteOrderMark: true),
            _ => throw new ArgumentException("unknown encoding " + name, nameof(name)),
        };
    }

    private static void WriteSettingsBytes(TempDirectory root, byte[] bytes)
        => File.WriteAllBytes(root.Combine(SettingsFile.FileName), bytes);

    [Fact]
    public void APathCheckedOnDisk_IsCaseSensitive()
    {
        SettingsLoadResult result = SettingsTestKit.LoadFromDisk(root =>
        {
            _ = root.WriteFile("docs/readme.md", "x");
            _ = root.WriteFile(SettingsFile.FileName, SettingsTestKit.Docs("\"knowledgeRoot\": \"Docs\""));
        });

        Assert.Equal("docs.knowledgeRoot", SettingsTestKit.Paths(result));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASymlinkedSettingsFile_IsRefused(bool targetOutsideTheRepository)
    {
        using TempDirectory outside = new();
        SettingsLoadResult result = SettingsTestKit.LoadFromDisk(root => LinkSettingsFile(root, targetOutsideTheRepository ? outside : root));

        SettingsTestKit.AssertSingleError(result, "$", "symbolic link");
    }

    [Fact]
    public void APathThroughASymlinkedDirectory_DoesNotExist()
    {
        using TempDirectory root = new();
        using TempDirectory outside = new();
        _ = outside.WriteFile("secret.md", "x");
        Link(root.Combine("link"), outside.Path, directory: true);
        DiskSettingsRepository repository = new(root.Path);

        Assert.Equal([false, false], [repository.Exists("link/secret.md"), repository.Exists("link")]);
    }

    // #1221: a link whose target is missing is still a link: refused, never taken as "no settings file" (which would fall
    // back to the defaults).
    [Fact]
    public void ADanglingSymlinkedSettingsFile_IsRefusedNotTakenAsAbsent()
    {
        using TempDirectory outside = new();
        SettingsLoadResult result = SettingsTestKit.LoadFromDisk(root => Link(root.Combine(SettingsFile.FileName), outside.Combine("missing.json"), directory: false));

        SettingsTestKit.AssertSingleError(result, "$", "symbolic link");
    }

    // #1221: the last segment of a setting path is checked like every other: a link to a file of the repository itself is
    // still a link, and the path does not exist for the gate.
    [Fact]
    public void APathWhoseLastSegmentIsASymlinkedFile_DoesNotExist()
    {
        using TempDirectory root = new();
        string real = root.WriteFile("docs/readme.md", "x");
        Link(root.Combine("docs", "link.md"), real, directory: false);
        DiskSettingsRepository repository = new(root.Path);

        Assert.Equal([true, false], [repository.Exists("docs/readme.md"), repository.Exists("docs/link.md")]);
    }

    // #1221: a setting that names a linked directory is an error at the setting's key path.
    [Fact]
    public void ASettingPathThatIsASymlinkedDirectory_IsAnErrorAtItsKeyPath()
    {
        using TempDirectory outside = new();
        _ = outside.WriteFile("readme.md", "x");
        SettingsLoadResult result = SettingsTestKit.LoadFromDisk(root =>
        {
            Link(root.Combine("docs"), outside.Path, directory: true);
            _ = root.WriteFile(SettingsFile.FileName, SettingsTestKit.Docs("\"knowledgeRoot\": \"docs\""));
        });

        Assert.Equal("docs.knowledgeRoot", SettingsTestKit.Paths(result));
    }

    private static void LinkSettingsFile(TempDirectory root, TempDirectory targetHolder)
    {
        string target = targetHolder.WriteFile("real.json", SettingsTestKit.Docs(string.Empty));
        Link(root.Combine(SettingsFile.FileName), target, directory: false);
    }

    private static void Link(string link, string target, bool directory)
    {
        try
        {
            _ = directory ? Directory.CreateSymbolicLink(link, target) : File.CreateSymbolicLink(link, target);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            Assert.Skip("symbolic links cannot be created here");
        }
    }
}
