using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// <see cref="LoadResultReader"/>, the file and the envelope (#1369 S2b, plan section 1.3): the child's exit code, the result
/// file (a link, a FIFO, a directory, a second hard link, past the size bound, missing, empty), the strict JSON contract (JSON
/// null, an unknown or repeated member, a nesting past the depth bound), the exact schema and nonce, the status against the exit
/// code, and the child's own Failed answer. Every refusal here is SY-SANDBOX: the child did not deliver a valid answer.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class LoadResultReaderFileTests : IDisposable
{
    private const string Sandbox = LoadOutcome.SandboxRuleId;

    private readonly LoadResultLab _lab = new();

    public void Dispose() => _lab.Dispose();

    [Fact]
    public void AValidResult_IsAcceptedWithBothProjects()
    {
        ValidatedLoadResult result = _lab.Accepted();

        Assert.Equal(["App", "Core"], result.Projects.Select(p => p.Name), StringComparer.Ordinal);
        Assert.Equal(_lab.AppSource, Assert.Single(result.Projects[0].Documents).Path);
        Assert.Equal(1, Assert.Single(result.Projects[0].ProjectReferences).ProjectId);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(-1)]
    [InlineData(137)]
    public void AnExitCodeOtherThanZeroOrTwo_IsRefused(int exitCode)
    {
        LoadOutcome.Failed failure = _lab.Refused(Sandbox, string.Create(CultureInfo.InvariantCulture, $"the load child exited with {exitCode}, not 0 or 2"), exitCode);

        Assert.StartsWith("the workspace load result was refused: ", failure.Reason, StringComparison.Ordinal);
        Assert.EndsWith(" (#1369)", failure.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AMissingFile_IsRefused()
        => LoadResultLab.AssertRefused(_lab.ReadAsWritten(), Sandbox, "was not read");

    [Fact]
    public void AnEmptyFile_IsRefused()
    {
        File.WriteAllBytes(_lab.ResultPath, []);

        _ = LoadResultLab.AssertRefused(_lab.ReadAsWritten(), Sandbox, "the result file is empty");
    }

    // The result file is a link to a valid result elsewhere: refused before it is opened.
    [Fact]
    public void ALinkAtTheFile_IsRefused()
    {
        string elsewhere = _lab.Combine("elsewhere.json");
        File.WriteAllText(elsewhere, _lab.Json.ToJsonString());
        _ = File.CreateSymbolicLink(_lab.ResultPath, elsewhere);

        _ = LoadResultLab.AssertRefused(_lab.ReadAsWritten(), Sandbox, "was not read");
    }

    // The valid result written once, then given a second name inside the run directory: a hard link is refused like a link.
    [Fact]
    public void AHardLinkedFile_IsRefused()
    {
        string first = Path.Combine(_lab.RunDirectory, "first.json");
        File.WriteAllText(first, _lab.Json.ToJsonString());
        SpecialFiles.HardLink(first, _lab.ResultPath);

        _ = LoadResultLab.AssertRefused(_lab.ReadAsWritten(), Sandbox, "was not read");
    }

    [Fact]
    public void AFifo_IsRefusedWithoutBlocking()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "mkfifo is Linux's");
        SpecialFiles.Fifo(_lab.ResultPath);

        _ = LoadResultLab.AssertRefused(_lab.ReadAsWritten(), Sandbox, "was not read");
    }

    [Fact]
    public void ADirectory_IsRefused()
    {
        _ = Directory.CreateDirectory(_lab.ResultPath);

        _ = LoadResultLab.AssertRefused(_lab.ReadAsWritten(), Sandbox, "was not read");
    }

    // One byte past the 128 MiB bound (a sparse file: nothing is written): refused before it is read, never cut.
    [Fact]
    public void AFilePastTheSizeBound_IsRefused()
    {
        using (FileStream stream = new(_lab.ResultPath, FileMode.CreateNew))
        {
            stream.SetLength(LoadResultBounds.MaxFileBytes + 1);
        }

        _ = LoadResultLab.AssertRefused(_lab.ReadAsWritten(), Sandbox, "was not read");
    }

    [Fact]
    public void JsonNull_IsRefused()
    {
        File.WriteAllText(_lab.ResultPath, "null");

        _ = LoadResultLab.AssertRefused(_lab.ReadAsWritten(), Sandbox, "the result file holds JSON null");
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("not json")]
    public void NotAResult_IsRefused(string text)
    {
        File.WriteAllText(_lab.ResultPath, text);

        _ = LoadResultLab.AssertRefused(_lab.ReadAsWritten(), Sandbox, "the result file is not a schema v1 load result: ");
    }

    [Fact]
    public void AnUnknownMember_IsRefused()
    {
        _lab.Json["extra"] = 1;

        _ = _lab.Refused(Sandbox, "the result file is not a schema v1 load result: ");
    }

    [Fact]
    public void AnUnknownMemberInAProject_IsRefused()
    {
        _lab.App["analyzerReferences"] = new JsonArray();

        _ = _lab.Refused(Sandbox, "the result file is not a schema v1 load result: ");
    }

    // A required member left out (here the nonce) is no default.
    [Fact]
    public void AMissingMember_IsRefused()
    {
        _ = _lab.Json.Remove("nonce");

        _ = _lab.Refused(Sandbox, "the result file is not a schema v1 load result: ");
    }

    // The same member twice: the second may not silently win.
    [Fact]
    public void ARepeatedMember_IsRefused()
    {
        string text = _lab.Json.ToJsonString();
        File.WriteAllText(_lab.ResultPath, "{\"schema\":1," + text[1..]);

        _ = LoadResultLab.AssertRefused(_lab.ReadAsWritten(), Sandbox, "the result file is not a schema v1 load result: ");
    }

    // A nesting past MaxDepth (16): the schema has no member that deep (its deepest is 6), so the contract refuses the deep
    // value at its first token that does not fit (an unknown member, an array where a string goes) before the depth bound is
    // reached; either way it is refused, never read on a best-effort basis.
    [Theory]
    [InlineData("deep")]
    [InlineData("nonce")]
    public void ANestingPastTheDepthBound_IsRefused(string member)
    {
        _lab.Json[member] = JsonNode.Parse(new string('[', 20) + new string(']', 20));

        _ = _lab.Refused(Sandbox, "the result file is not a schema v1 load result: ");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void AnotherSchema_IsRefused(int schema)
    {
        _lab.Json["schema"] = schema;

        _ = _lab.Refused(Sandbox, string.Create(CultureInfo.InvariantCulture, $"the result has schema {schema}, not 1"));
    }

    [Theory]
    [InlineData("00112233445566778899AABBCCDDEEFE")]
    [InlineData("00112233445566778899aabbccddeeff")]
    [InlineData("")]
    public void AnotherNonce_IsRefused(string nonce)
    {
        _lab.Json["nonce"] = nonce;

        _ = _lab.Refused(Sandbox, "the result's nonce is not the one the request carried");
    }

    // Ok with exit 2, Failed with exit 0, Ok carrying a failure entry, Failed without one: each an inconsistent answer.
    [Theory]
    [InlineData("Ok", 2, false)]
    [InlineData("Failed", 0, true)]
    [InlineData("Ok", 0, true)]
    [InlineData("Failed", 2, false)]
    public void AStatusThatDoesNotGoWithTheExitCode_IsRefused(string status, int exitCode, bool withFailure)
    {
        _lab.Json["status"] = status;
        _lab.Json["failure"] = withFailure ? new JsonObject { ["reason"] = "r", ["ruleId"] = "SY-LOAD" } : null;

        _ = _lab.Refused(Sandbox, string.Create(CultureInfo.InvariantCulture, $"the result's status {status} does not go with the exit code {exitCode}"), exitCode);
    }

    // The status by number: 0 and 1 name the defined values, which the contract maps like their names; any other is refused.
    [Fact]
    public void AnUndefinedStatusNumber_IsRefused()
    {
        _lab.Json["status"] = 7;

        _ = _lab.Refused(Sandbox, "the result's status 7 does not go with the exit code 0");
    }

    // The child's own valid Failed answer: its rule id, its reason neutralised (a control and a bidi character shown escaped).
    [Theory]
    [InlineData("SY-LOAD")]
    [InlineData("SY-SANDBOX")]
    public void AValidFailedAnswer_IsTheChildsFailureNeutralised(string ruleId)
    {
        Failed("the load \u001b[31mfailed\u202e", ruleId);

        LoadOutcome.Failed failure = LoadResultLab.AssertRefused(_lab.Read(2), ruleId, "the load ");

        Assert.DoesNotContain('\u001b', failure.Reason);
        Assert.DoesNotContain('\u202e', failure.Reason);
        Assert.DoesNotContain("the workspace load result was refused", failure.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SY-POLICYVERSION")]
    [InlineData("sy-load")]
    [InlineData("")]
    public void AFailedAnswerWithAnotherRuleId_IsRefused(string ruleId)
    {
        Failed("reason", ruleId);

        _ = _lab.Refused(Sandbox, "the result's failure names the rule id ", 2);
    }

    [Fact]
    public void AFailedAnswerWithAReasonPastItsBound_IsRefused()
    {
        Failed(new string('r', LoadResultBounds.MaxMessageLength + 1), "SY-LOAD");

        _ = _lab.Refused(Sandbox, "the failure reason has 8193 chars, more than the bound of 8192", 2);
    }

    [Fact]
    public void AWrittenFailedResult_RoundTrips()
    {
        File.WriteAllBytes(_lab.ResultPath, Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(LoadResultWriter.Failed(LoadResultLab.Nonce, new LoadOutcome.Failed("no SDK", "SY-SANDBOX")), LoadResultJsonContext.Default.LoadResult)));

        LoadOutcome.Failed failure = LoadResultLab.AssertRefused(_lab.ReadAsWritten(2), Sandbox, "no SDK");

        Assert.Equal("no SDK", failure.Reason);
    }

    private void Failed(string reason, string ruleId)
    {
        _lab.Json["status"] = "Failed";
        _lab.Json["failure"] = new JsonObject { ["reason"] = reason, ["ruleId"] = ruleId };
    }
}
