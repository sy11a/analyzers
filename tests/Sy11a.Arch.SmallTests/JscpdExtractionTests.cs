using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// Extracting the pinned executable from the downloaded jscpd tarball.
/// </summary>
public sealed class JscpdExtractionTests
{
    private static readonly byte[] _executableBytes = Encoding.UTF8.GetBytes("#!executable-bytes");
    private static readonly byte[] _licenseBytes = Encoding.UTF8.GetBytes("LICENSE-bytes");

    private static JscpdPlatform Platform() => JscpdPolicy.Platforms[0];

    private static UstarTarEntry RegularFile(string name, byte[] content)
        => new(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(content) };

    private static async Task WriteTarballAsync(string path, params TarEntry[] entries)
    {
        FileStream file = File.Create(path);
        await using (file.ConfigureAwait(false))
        {
            GZipStream gzip = new(file, CompressionLevel.Fastest);
            await using (gzip.ConfigureAwait(false))
            {
                TarWriter writer = new(gzip, leaveOpen: true);
                await using (writer.ConfigureAwait(false))
                {
                    foreach (TarEntry entry in entries)
                    {
                        await writer.WriteEntryAsync(entry, TestContext.Current.CancellationToken);
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("jscpd-x/")]
    public async Task Extract_TarballWithLicenseAndExecutable_WritesExactlyTheExecutableBytesAsync(string prefix)
    {
        using TempDirectory temp = new();
        JscpdPlatform platform = Platform();
        string tarball = temp.Combine("jscpd.tar.gz");
        string target = temp.Combine("out", "jscpd-exe");
        _ = Directory.CreateDirectory(temp.Combine("out"));
        await WriteTarballAsync(
            tarball,
            RegularFile(prefix + "LICENSE", _licenseBytes),
            RegularFile(prefix + platform.Executable, _executableBytes));

        string? hint = await JscpdInstaller.ExtractExecutableAsync(tarball, target, platform, TestContext.Current.CancellationToken);

        Assert.Null(hint);
        Assert.Equal(_executableBytes, await File.ReadAllBytesAsync(target, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Extract_TarballWithoutTheExecutable_ReturnsAHintNamingTheEntryAndWritesNothingAsync()
    {
        using TempDirectory temp = new();
        JscpdPlatform platform = Platform();
        string tarball = temp.Combine("jscpd.tar.gz");
        string target = temp.Combine("jscpd-exe");
        await WriteTarballAsync(tarball, RegularFile("LICENSE", _licenseBytes));

        string? hint = await JscpdInstaller.ExtractExecutableAsync(tarball, target, platform, TestContext.Current.CancellationToken);

        Assert.NotNull(hint);
        Assert.Contains($"'{platform.Executable}'", hint, StringComparison.Ordinal);
        Assert.False(File.Exists(target));
    }

    [Theory]
    [InlineData(TarEntryType.Directory)]
    [InlineData(TarEntryType.SymbolicLink)]
    public async Task Extract_NonRegularEntryWithTheExecutableName_IsNotExtractedAsync(TarEntryType type)
    {
        using TempDirectory temp = new();
        JscpdPlatform platform = Platform();
        string tarball = temp.Combine("jscpd.tar.gz");
        string target = temp.Combine("jscpd-exe");
        UstarTarEntry entry = new(type, platform.Executable);
        if (type is TarEntryType.SymbolicLink)
        {
            entry.LinkName = "LICENSE";
        }

        await WriteTarballAsync(tarball, RegularFile("LICENSE", _licenseBytes), entry);

        string? hint = await JscpdInstaller.ExtractExecutableAsync(tarball, target, platform, TestContext.Current.CancellationToken);

        Assert.NotNull(hint);
        Assert.False(File.Exists(target));
    }

    [Fact]
    public async Task Extract_CorruptFile_ReturnsACouldNotExtractHintWithoutThrowingAsync()
    {
        using TempDirectory temp = new();
        JscpdPlatform platform = Platform();
        string tarball = temp.WriteFile("jscpd.tar.gz", "this is not a gzip stream at all");
        string target = temp.Combine("jscpd-exe");

        string? hint = await JscpdInstaller.ExtractExecutableAsync(tarball, target, platform, TestContext.Current.CancellationToken);

        Assert.NotNull(hint);
        Assert.Contains("could not extract", hint, StringComparison.Ordinal);
    }
}
