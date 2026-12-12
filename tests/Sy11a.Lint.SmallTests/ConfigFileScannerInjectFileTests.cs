using System.Security.Cryptography;
using System.Text;
using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The test for "is this file the gate's own inject globalconfig" in <see cref="ConfigFileScanner"/>: only the file whose resolved path and
/// SHA-256 both match the run's <see cref="InjectPolicy"/> drops its arch-owned <c>severity = none</c> line, every other file keeps the finding.
/// </summary>
public sealed class ConfigFileScannerInjectFileTests : IDisposable
{
    private const string NoneLine = "dotnet_diagnostic.SYA0101.severity = none";
    private const string Content = "is_global = true\nglobal_level = 300\n" + NoneLine + "\n";

    private readonly InjectLayout _layout = new("sy11a-injectfile-");

    public void Dispose() => _layout.Dispose();

    private static string Sha(string content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();

    private string WriteInject(string content = Content, string relative = "inject.globalconfig")
    {
        string path = Path.Combine(_layout.TempRoot, relative);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static ConfigFileSnapshot SnapshotOf(string path, string content)
    {
        ConfigFileSnapshot snapshot = new();
        snapshot.Add(path, Encoding.UTF8.GetBytes(content));
        return snapshot;
    }

    // The number of SY-SEVERITY findings the scan of the one file leaves: 0 when the inject exemption dropped the arch-owned line.
    private int Findings(
        string file,
        InjectPolicy? inject,
        ConfigFileSnapshot? snapshot = null,
        IReadOnlyDictionary<string, string>? rawSpellings = null)
    {
        CompiledProject project = new("App", "net10.0", "app.sarif")
        {
            ConfigFiles = [file],
            RawConfigSpellings = rawSpellings ?? new Dictionary<string, string>(StringComparer.Ordinal),
        };
        CheckState state = new(_layout.Repository, _layout.Trust(), SelfPolicy: false, TrackedFiles.Unavailable, Inject: inject, ConfigFiles: snapshot);
        RuleCatalog catalog = RuleCatalog.Parse("""{"rules":[{"id":"SYA0101","title":"T","decision":{"severity":"error"}}]}""");
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups = [];

        ConfigFileScanner.Scan(state, project, catalog, new BypassFileCache(_layout.Repository, TrackedFiles.Unavailable, selfPolicy: false, snapshot), groups);

        return groups.Count;
    }

    [Fact]
    public void WithoutAnInjectPolicy_TheLineIsReported() =>
        Assert.Equal(1, Findings(WriteInject(), inject: null));

    [Fact]
    public void AnEmptyInjectPath_TheLineIsReported()
    {
        string file = WriteInject();

        Assert.Equal(1, Findings(file, _layout.Policy(string.Empty, Sha(Content))));
    }

    [Fact]
    public void AFileWithAnUntrustedSpelling_TheLineIsReported()
    {
        _ = Directory.CreateDirectory(Path.Combine(_layout.TempRoot, "sub"));
        string file = WriteInject();
        string dotted = Path.Combine(_layout.TempRoot, "sub", "..", "inject.globalconfig");

        Assert.Equal(1, Findings(dotted, _layout.Policy(dotted, Sha(Content))));
        Assert.Equal(0, Findings(file, _layout.Policy(file, Sha(Content))));
    }

    [Fact]
    public void AFileWithTheSameNameAndBytesElsewhere_TheLineIsReported()
    {
        string written = WriteInject();
        string other = WriteInject(relative: "other/inject.globalconfig");

        Assert.Equal(1, Findings(other, _layout.Policy(written, Sha(Content))));
    }

    [Fact]
    public void AFileTheSnapshotDoesNotHold_TheLineIsReported()
    {
        string file = WriteInject();
        string unrelated = Path.Combine(_layout.TempRoot, "unrelated.globalconfig");

        Assert.Equal(1, Findings(file, _layout.Policy(file, Sha(Content)), SnapshotOf(unrelated, Content)));
    }

    // The recorded hash: "" (none recorded), another file's hash, the written bytes' hash, and the same hash in upper case.
    [Theory]
    [InlineData("", 1)]
    [InlineData("other bytes", 1)]
    [InlineData(null, 0)]
    [InlineData("upper", 0)]
    public void TheRecordedHash_DecidesWhetherTheLineIsExempt(string? recorded, int findings)
    {
        string file = WriteInject();
        string hash = recorded switch
        {
            "" => string.Empty,
            null => Sha(Content),
            "upper" => Sha(Content).ToUpperInvariant(),
            _ => Sha(recorded),
        };

        Assert.Equal(findings, Findings(file, _layout.Policy(file, hash)));
    }

    [Fact]
    public void ASnapshotHoldingTheWrittenBytes_IsExempt_WhateverTheDiskNowHolds()
    {
        string file = WriteInject(Content + "# changed on disk\n");

        Assert.Equal(0, Findings(file, _layout.Policy(file, Sha(Content)), SnapshotOf(file, Content)));
    }

    [Fact]
    public void ASnapshotHoldingOtherBytes_IsReported_WhileTheDiskHoldsTheWrittenFile()
    {
        string file = WriteInject();

        Assert.Equal(1, Findings(file, _layout.Policy(file, Sha(Content)), SnapshotOf(file, Content + "# swapped\n")));
    }
}
