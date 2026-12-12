using System.Text.Json.Nodes;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// Case 0006 R-083 and R-011 against the real <c>sy11a-lint check --changed --workspace</c>: a suppression written on a
/// changed line fails at its own line, an old one stays a bypass, and a changed or new editorconfig severity line fails.
/// One shared git repository (App -> Lib), reset between tests.
/// </summary>
public sealed class ProfileSuppressionEndToEndTests : IClassFixture<ProfileRepoFixture>, IAsyncLifetime
{
    private const string Legacy = "App/Legacy.cs";
    private const string Pragma = "#pragma warning disable CA1822";
    private const string Restore = "#pragma warning restore CA1822";

    private readonly ProfileRepoFixture _repo;

    public ProfileSuppressionEndToEndTests(ProfileRepoFixture repo)
        => _repo = repo;

    public async ValueTask InitializeAsync() => await _repo.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task APragmaOnAChangedLineThatSilencesAFindingOnAnUnchangedLine_FailsAtThePragmaAsync()
    {
        int pragmaLine = AddSuppressionAroundFirst();

        ProfileRun run = await _repo.CheckAsync();

        run.AssertExit(1);
        Assert.Equal("findings", run.Status);
        JsonNode failing = Assert.Single(run.Failing);
        Assert.Equal(("SY-SUPPRESS", Legacy, pragmaLine), (ProfileRun.RuleOf(failing), ProfileRun.PathOf(failing), ProfileRun.LineOf(failing)));
        Assert.Contains("CA1822", (string)failing["message"]!, StringComparison.Ordinal);
        Assert.DoesNotContain(run.Failing, f => ProfileRun.RuleOf(f) is "CA1822");
    }

    [Fact]
    public async Task ASuppressMessageAttributeOnAChangedLine_FailsAtTheAttributeAsync()
    {
        List<string> lines = [.. _repo.ReadLines(Legacy)];
        int first = lines.FindIndex(l => l.Contains("internal int First()", StringComparison.Ordinal));
        lines.Insert(first, "    [System.Diagnostics.CodeAnalysis.SuppressMessage(\"Performance\", \"CA1822:Mark members as static\")]");
        _repo.WriteLines(Legacy, lines);

        ProfileRun run = await _repo.CheckAsync();

        run.AssertExit(1);
        JsonNode failing = Assert.Single(run.Failing);
        Assert.Equal(("SY-SUPPRESS", Legacy, first + 1), (ProfileRun.RuleOf(failing), ProfileRun.PathOf(failing), ProfileRun.LineOf(failing)));
    }

    [Fact]
    public async Task AnOldSuppressionOnUnchangedLines_StaysABypassAndDoesNotFailAsync()
    {
        _ = AddSuppressionAroundFirst();
        await CommitOnBaseAsync("an old suppression");
        EditLine(Legacy, "// the second legacy method", "// the second legacy method, edited");

        ProfileRun run = await _repo.CheckAsync();

        run.AssertClean();
        Assert.Contains(run.Bypasses, b => (string)b["ruleId"]! is "SY-SUPPRESS" && (string)b["path"]! is Legacy);
    }

    [Fact]
    public async Task AChangedLineOfATrackedEditorconfigThatLowersASeverity_FailsAtThatLineAsync()
    {
        _repo.Write("App/.editorconfig", "[*.cs]\nindent_size = 4\n");
        await CommitOnBaseAsync("an editorconfig");
        _repo.Write("App/.editorconfig", "[*.cs]\ndotnet_diagnostic.CA1861.severity = none\n");

        ProfileRun run = await _repo.CheckAsync();

        run.AssertExit(1);
        JsonNode failing = Assert.Single(run.Failing, f => ProfileRun.RuleOf(f) is "SY-SEVERITY");
        Assert.Equal(("App/.editorconfig", 2), (ProfileRun.PathOf(failing), ProfileRun.LineOf(failing)));
        Assert.Empty(run.Bypasses);
    }

    // #1338: SYS0006 suppresses CA1852 on a DispatchProxy subclass, an allowlisted suppression. In profile mode the build loads
    // the suppressor from the verified inject copy, which is a trusted source of its own; the exemption must hold there as it
    // does in full mode. The report keeps no result for an honoured exemption, so the row reads it from the other side:
    // neither a SY-SUPPRESS nor a CA1852 finding fails, while Forwarder.cs was analysed (its MA0182 warning is there).
    [Fact]
    public async Task ADispatchProxySubclassOnAChangedLine_KeepsTheSys0006ExemptionAsync()
    {
        _repo.Write(
            "App/Forwarder.cs",
            """
            using System.Reflection;

            namespace App;

            internal class Forwarder : DispatchProxy
            {
                protected override object Invoke(MethodInfo targetMethod, object[] args) => null;
            }
            """);

        ProfileRun run = await _repo.CheckAsync();

        AssertTheExemptionHolds(run, "CA1852", "Forwarder");
    }

    // #1351: MAS0002 suppresses CA1822 on a System.Text.Json-annotated property, an allowlisted suppression. In profile mode
    // the build loads Meziantou from the verified inject copy at the pinned version; the exemption must hold there as it does
    // in full mode (read the same way as the SYS0006 row above).
    [Fact]
    public async Task AJsonPropertyOnAChangedLine_KeepsTheMas0002ExemptionAsync()
    {
        _repo.Write(
            "App/Payload.cs",
            """
            using System.Text.Json.Serialization;

            namespace App;

            internal sealed class Payload
            {
                [JsonPropertyName("value")]
                public int Value => 42;
            }
            """);

        ProfileRun run = await _repo.CheckAsync();

        AssertTheExemptionHolds(run, "CA1822", "Payload");
    }

    // An honoured exemption leaves no result, so the row reads it from the other side: neither a SY-SUPPRESS nor a finding of
    // the suppressed rule fails, the run had no problems, and the file was analysed (its MA0182 warning names the type).
    private static void AssertTheExemptionHolds(ProfileRun run, string suppressedRule, string analysedType)
    {
        string described = run.Describe();
        JsonNode[] suppress = [.. run.Failing.Where(f => ProfileRun.RuleOf(f) is "SY-SUPPRESS" || ProfileRun.RuleOf(f) == suppressedRule)];
        Assert.True(suppress.Length is 0, string.Join(Environment.NewLine, suppress.Select(f => $"{ProfileRun.RuleOf(f)}: {f["message"]}")) + Environment.NewLine + described);
        Assert.True(run.Problems.Length is 0, described);
        Assert.True(run.Run.ExitCode is 0 or 1, described);
        Assert.Contains(run.Warnings, f => ProfileRun.RuleOf(f) is "MA0182" && ((string)f["message"]!).Contains($"'{analysedType}'", StringComparison.Ordinal));
    }

    // Puts a disable above the first legacy method and a restore below it; returns the 1-based line of the disable.
    private int AddSuppressionAroundFirst()
    {
        List<string> lines = [.. _repo.ReadLines(Legacy)];
        int first = lines.FindIndex(l => l.Contains("internal int First()", StringComparison.Ordinal));
        int close = lines.FindIndex(first, l => l is "    }");
        lines.Insert(close + 1, Restore);
        lines.Insert(first, Pragma);
        _repo.WriteLines(Legacy, lines);
        return first + 1;
    }

    private async Task CommitOnBaseAsync(string message)
    {
        _ = await Git.RunAsync(_repo.Root, "add", "-A");
        _ = await Git.RunAsync(_repo.Root, "commit", "-q", "-m", message);
        _ = await Git.RunAsync(_repo.Root, "branch", "-f", "base", "HEAD");
    }

    private void EditLine(string relativePath, string oldText, string newText)
    {
        string[] lines = _repo.ReadLines(relativePath);
        int index = Array.FindIndex(lines, l => l.Contains(oldText, StringComparison.Ordinal));
        Assert.True(index >= 0, $"'{oldText}' is not in {relativePath}.");
        lines[index] = lines[index].Replace(oldText, newText, StringComparison.Ordinal);
        _repo.WriteLines(relativePath, lines);
    }
}
