namespace Sy11a.Opsec.Tests;

/// <summary>
/// Every refusal of the protected list through the tool (case 0013 R-005, R-011): exit 2, one SYO-LIST problem in the SARIF,
/// one <c>REFUSE SYO-LIST cannot-run</c> line on stderr that names the reason, and no output that names the list's path or
/// a fragment.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class CheckListCliTests
{
    // The value of SY11A_OPSEC_LIST for one refusal row, with the list (or what stands in its place) arranged for it.
    private static string? ArrangeList(OpsecFixture fixture, string shape)
    {
        switch (shape)
        {
            case "unset":
                {
                    return null;
                }

            case "empty variable":
                {
                    return string.Empty;
                }

            case "relative":
                {
                    return "protected.txt";
                }

            case "missing":
                {
                    return fixture.ListPath;
                }

            case "directory":
                {
                    _ = Directory.CreateDirectory(fixture.ListPath);
                    return fixture.ListPath;
                }

            case "no fragment":
                {
                    fixture.WriteList("# zzqcomment", string.Empty);
                    return fixture.ListPath;
                }

            case "short fragment":
                {
                    fixture.WriteList("zzqvendor", "# comment", "zq");
                    return fixture.ListPath;
                }

            case "inside the work tree":
                {
                    fixture.Write("private/list.txt", "zzqvendor\n");
                    return fixture.FullPath("private/list.txt");
                }

            case "linked into the work tree":
                {
                    fixture.Write("private/list.txt", "zzqvendor\n");
                    _ = File.CreateSymbolicLink(fixture.ListPath, fixture.FullPath("private/list.txt"));
                    return fixture.ListPath;
                }

            default:
                {
                    throw new ArgumentOutOfRangeException(nameof(shape), shape, "no such list shape");
                }
        }
    }

    [Theory]
    [InlineData("unset", "the environment variable SY11A_OPSEC_LIST is not set")]
    [InlineData("empty variable", "the environment variable SY11A_OPSEC_LIST is not set")]
    [InlineData("relative", "the list path is relative")]
    [InlineData("missing", "the list file does not exist")]
    [InlineData("directory", "the list file is a directory, not a regular file")]
    [InlineData("no fragment", "the list file holds no fragment")]
    [InlineData("short fragment", "line 3 of the list holds a fragment shorter than 3 characters")]
    [InlineData("inside the work tree", "resolves inside the scanned repository's work tree")]
    [InlineData("linked into the work tree", "resolves inside the scanned repository's work tree")]
    public async Task A_list_the_gate_cannot_hold_exits_2_with_SYO_LIST_naming_the_reasonAsync(string shape, string reason)
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync();
        string? list = ArrangeList(fixture, shape);

        OpsecRun run = await OpsecTool.RunAsync(fixture.Repository, list, "check", "--full");

        Assert.True(run.ExitCode is 2, run.Describe());
        new OpsecResult(run, fixture.DefaultSarif).AssertRefused("SYO-LIST", reason);
        string sarif = await File.ReadAllTextAsync(fixture.DefaultSarif, TestContext.Current.CancellationToken);
        foreach (string text in new[] { run.Output, run.Error, sarif })
        {
            Assert.DoesNotContain(fixture.SideDirectory, text, StringComparison.Ordinal);
            Assert.DoesNotContain("zzq", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData("zq")]
    // M3 of the review of #1300/#1305: a fragment holding a format character (U+200B) is refused like a short one, without
    // an echo of the entry.
    [InlineData("zzq\u200Bproject")]
    public async Task The_list_is_read_before_anything_is_scanned_and_its_refusal_echoes_no_entryAsync(string secondEntry)
    {
        // A tracked hit and a list that cannot be read: the run refuses on the list, it never scans with a half list.
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor", secondEntry);
        await fixture.CommitAsync(("a.txt", "zzqvendor\n"));

        OpsecResult result = await fixture.CheckAsync(2, "check", "--full");

        result.AssertRefused("SYO-LIST", "line 2 of the list");
        string sarif = await File.ReadAllTextAsync(fixture.DefaultSarif, TestContext.Current.CancellationToken);
        foreach (string text in new[] { result.Run.Output, result.Run.Error, sarif })
        {
            NoEcho.AssertNone(text, "zzq", "project", "u200B");
        }
    }

    [Fact]
    public async Task A_list_with_a_byte_order_mark_finds_its_first_entryAsync()
    {
        // M3 of the review of #1300/#1305: the first entry of a list an editor saved with a BOM is still a fragment.
        using OpsecFixture fixture = await OpsecFixture.CreateAsync();
        await File.WriteAllBytesAsync(fixture.ListPath, [0xEF, 0xBB, 0xBF, .. "zzqvendor\n"u8], TestContext.Current.CancellationToken);
        await fixture.CommitAsync(("a.txt", "a zzqvendor line\n"));

        OpsecResult result = await fixture.CheckAsync(1, "check", "--full");

        Assert.Equal(("a.txt", 1, 3, "protected identifier (list entry 1)"), result.SingleHit());
    }
}
