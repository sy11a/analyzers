namespace Sy11a.Opsec.Tests;

/// <summary>
/// One finished run of the tool with the SARIF file it wrote, and the assertions the CLI rows share: the one SYO0001 hit
/// of a run, a clean run and its header lines, and a refusal with its problem id and REFUSE line (R-005).
/// </summary>
internal sealed record OpsecResult(OpsecRun Run, string SarifPath)
{
    public OpsecSarif Sarif => OpsecSarif.Read(SarifPath);

    /// <summary>
    /// The one finding of the run, which must be SYO0001, with the one REFUSE line that blocks on it.
    /// </summary>
    public (string Uri, int Line, int Column, string Message) SingleHit()
    {
        (string ruleId, string uri, int line, int column, string message) = Assert.Single(Sarif.Results);
        Assert.Equal("SYO0001", ruleId);
        Assert.Equal("REFUSE SYO0001 block " + message, Assert.Single(Run.RefuseLines));
        return (uri, line, column, message);
    }

    /// <summary>
    /// The file names of the findings, in report order.
    /// </summary>
    public IReadOnlyList<string> HitFiles => [.. Sarif.Results.Select(static result => Path.GetFileName(result.Uri))];

    public void AssertHeader(params string[] lines)
    {
        foreach (string line in lines)
        {
            Assert.Contains(line + Environment.NewLine, Run.Output, StringComparison.Ordinal);
        }
    }

    public void AssertClean(params string[] headerLines)
    {
        Assert.Empty(Sarif.Results);
        Assert.Empty(Run.RefuseLines);
        AssertHeader(headerLines);
    }

    /// <summary>
    /// A refused run: the one problem of the SARIF file, no finding, and the one REFUSE line that names the problem and
    /// holds the reason.
    /// </summary>
    public void AssertRefused(string problemId, string reason)
    {
        Assert.Equal([problemId], Sy11a.Git.Tests.SarifFile.Read(SarifPath).ProblemIds, StringComparer.Ordinal);
        Assert.Empty(Sarif.Results);
        string refuse = Assert.Single(Run.RefuseLines);
        Assert.StartsWith("REFUSE " + problemId + " cannot-run ", refuse, StringComparison.Ordinal);
        Assert.Contains(reason, refuse, StringComparison.Ordinal);
    }
}
