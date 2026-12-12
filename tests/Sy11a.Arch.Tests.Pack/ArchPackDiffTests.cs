using System.Text.RegularExpressions;

namespace Sy11a.Arch.Tests;

/// <summary>
/// <c>sy11a-arch pack --diff</c> through the tool (0005 R-004, P4): the review pack of a change on a branch cut from <c>main</c>, as a child process with the real jscpd.
/// </summary>
public sealed partial class ArchPackDiffTests
{
    internal const string DebtManifest =
        "version: 1\n"
        + "layers:\n"
        + "  App:\n"
        + "    namespaces: [\"App\"]\n"
        + "  Legacy:\n"
        + "    namespaces: [\"App.Legacy\"]\n"
        + "rules:\n"
        + "  - from: App\n"
        + "    to: [\"@dotnet-core\"]\n"
        + "    principle: p\n"
        + "  - from: App\n"
        + "    to: [Legacy]\n"
        + "    principle: migration\n"
        + "    debt: true\n"
        + "    reason: \"old billing\"\n";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [GeneratedRegex(@"^<!-- sy11a-arch pack \S+ \| budget 2000 tokens \| jscpd \S+ \| diff main (?<sha>[0-9a-f]{12}) \| semantic: not built -->$", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DiffHeader { get; }

    [GeneratedRegex(@"^- clone App/(Near|Orders)\.cs:\d+-\d+ ~ App/(Near|Orders)\.cs:\d+-\d+$", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex CloneLine { get; }

    [GeneratedRegex(@"^- \S+ ~ \S+ \(App/\w+\.cs\): \d\.\d{3}$", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex CandidateLine { get; }

    // A near copy of the method of Orders (one added statement) in a class with the same member name and the same interface,
    // so it is a Type 3 clone and a structural candidate.
    private static async Task<string> NearCopyChangeAsync(TempDirectory directory)
    {
        string orders = DuplicatesRepository.Orders().Replace("public class OrderCalculator", "public class OrderCalculator : ICalculator", StringComparison.Ordinal);
        string solution = await DuplicatesRepository.BaseAsync(
            directory,
            ("architecture.yaml", DebtManifest),
            ("App/Orders.cs", orders),
            ("App/ICalculator.cs", "namespace App\n{\n    public interface ICalculator\n    {\n    }\n}\n"));
        string near = DuplicatesRepository.OriginalMethod.Replace("count++;\n", "count++;\n                subtotal += 0.01m;\n", StringComparison.Ordinal);
        string content = "using System.Collections.Generic;\n\nnamespace App\n{\n    public class Near : ICalculator\n    {\n" + near + "\n    }\n}\n";
        await DuplicatesRepository.ChangeAsync(directory, ("App/Near.cs", content));
        return solution;
    }

    [Fact]
    public async Task PackDiff_PrintsTheReviewPackSectionsInOrderWithTheDiffHeaderAsync()
    {
        using TempDirectory directory = new();
        string solution = await NearCopyChangeAsync(directory);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "--diff", "--base", "main", "--target", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        string[] lines = run.Output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        Match header = DiffHeader.Match(lines[0]);
        Assert.True(header.Success, run.Describe());
        string baseSha = (await DuplicatesRepository.GitAsync(directory.Path, "rev-parse", "main")).Output.Trim();
        Assert.Equal(baseSha[..12], header.Groups["sha"].Value);

        string[] headings = [.. lines.Where(static line => line.StartsWith("## ", StringComparison.Ordinal))];
        Assert.Equal<string>(["## Rules", "## Debt", "## Advisory", "## Catalog suggestions"], headings, StringComparer.Ordinal);
        string[] rules = [.. lines.SkipWhile(static line => line is not "## Rules").Skip(1).TakeWhile(static line => !line.StartsWith("## ", StringComparison.Ordinal))];
        Assert.Contains(rules, static line => line.StartsWith("- App -> ", StringComparison.Ordinal));
        string[] debt = [.. lines.SkipWhile(static line => line is not "## Debt").Skip(1).TakeWhile(static line => !line.StartsWith("## ", StringComparison.Ordinal))];
        Assert.Contains(debt, static line => line is "- App -> [L:Legacy] [migration] debt");
        string[] catalog = lines[(Array.IndexOf(lines, "## Catalog suggestions") + 1)..];
        Assert.StartsWith("- consolidate-duplicate: structural-candidate on reuse/", catalog[0], StringComparison.Ordinal);
        Assert.StartsWith("- consolidate-duplicate: type3-clone on clone/App/", catalog[^1], StringComparison.Ordinal);
        Assert.DoesNotContain("catalog: not built", run.Output, StringComparison.Ordinal);

        string[] advisory = [.. lines.SkipWhile(static line => line is not "## Advisory").Skip(1).TakeWhile(static line => !line.StartsWith("## ", StringComparison.Ordinal))];
        Assert.Contains(advisory, static line => CloneLine.IsMatch(line));
        Assert.Contains(advisory, static line => CandidateLine.IsMatch(line));
        Assert.All(advisory, static line => Assert.True(CloneLine.IsMatch(line) || CandidateLine.IsMatch(line), line));
        Assert.DoesNotContain("## Metrics", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("## Change coupling", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("## Structure", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("## Cut", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PackDiff_PrintsTheSameBytesTwiceAsync()
    {
        using TempDirectory directory = new();
        string solution = await NearCopyChangeAsync(directory);

        CommandRun first = await ArchTool.RunAsync(directory.Path, Token, "pack", "--diff", "--base", "main", "--target", solution);
        CommandRun second = await ArchTool.RunAsync(directory.Path, Token, "pack", "--diff", "--base", "main", "--target", solution);

        Assert.True(first.ExitCode is 0 && second.ExitCode is 0, first.Describe() + second.Describe());
        Assert.Equal(first.Output, second.Output);
    }

    [Fact]
    public async Task PackDiff_WritesNoFileAsync()
    {
        using TempDirectory directory = new();
        string solution = await NearCopyChangeAsync(directory);

        // The first run restores the project, which creates the ignored obj directory; the run after it must leave the status as it is.
        CommandRun warmUp = await ArchTool.RunAsync(directory.Path, Token, "pack", "--diff", "--base", "main", "--target", solution);
        Assert.True(warmUp.ExitCode is 0, warmUp.Describe());
        string before = (await DuplicatesRepository.GitAsync(directory.Path, "status", "--porcelain", "--ignored")).Output;
        IReadOnlyList<string> listing = ReportFixtures.Listing(directory);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "--diff", "--base", "main", "--target", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal(before, (await DuplicatesRepository.GitAsync(directory.Path, "status", "--porcelain", "--ignored")).Output);
        Assert.Equal(listing, ReportFixtures.Listing(directory));
    }

    [Fact]
    public async Task PackDiff_AMarkdownOnlyChangeIsTheHeaderAndTheNoChangedFilesLineAsync()
    {
        using TempDirectory directory = new();
        string solution = await DuplicatesRepository.BaseAsync(directory, ("App/Orders.cs", DuplicatesRepository.Orders()));
        await DuplicatesRepository.ChangeAsync(directory, ("README.md", "# notes\n"));

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "--diff", "--base", "main", "--target", solution);

        AssertNoChangedFiles(run);
    }

    [Fact]
    public async Task PackDiff_ADeletedCSharpFileIsTheHeaderAndTheNoChangedFilesLineAsync()
    {
        using TempDirectory directory = new();
        string solution = await DuplicatesRepository.BaseAsync(directory, ("App/Orders.cs", DuplicatesRepository.Orders()), ("App/Gone.cs", "namespace App\n{\n    public class Gone\n    {\n    }\n}\n"));
        _ = await DuplicatesRepository.GitAsync(directory.Path, "checkout", "-q", "-b", "change");
        File.Delete(directory.Combine("App", "Gone.cs"));
        await DuplicatesRepository.CommitAsync(directory.Path, "delete");

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "--diff", "--base", "main", "--target", solution);

        AssertNoChangedFiles(run);
    }

    [Fact]
    public async Task PackDiff_WithAFileArgumentIsExitTwoAsync()
    {
        using TempDirectory directory = new();
        string solution = await NearCopyChangeAsync(directory);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "--diff", "App/Near.cs", "--target", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("sy11a-arch: --diff takes no files", run.Error, StringComparison.Ordinal);
        Assert.Empty(run.Output);
    }

    [Fact]
    public async Task Pack_BaseWithoutDiffIsExitTwoAsync()
    {
        using TempDirectory directory = new();
        string solution = await NearCopyChangeAsync(directory);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "App/Near.cs", "--base", "main", "--target", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("sy11a-arch: --base needs --diff", run.Error, StringComparison.Ordinal);
        Assert.Empty(run.Output);
    }

    [Fact]
    public async Task PackDiff_ABaseRefGitDoesNotKnowIsExitTwoWithTheMessageOnStandardErrorAsync()
    {
        using TempDirectory directory = new();
        string solution = await NearCopyChangeAsync(directory);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "--diff", "--base", "no-such-ref", "--target", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.StartsWith("sy11a-arch: ", run.Error, StringComparison.Ordinal);
        Assert.Contains("no-such-ref", run.Error, StringComparison.Ordinal);
        Assert.Empty(run.Output);
    }

    private static void AssertNoChangedFiles(CommandRun run)
    {
        Assert.True(run.ExitCode is 0, run.Describe());
        string[] lines = run.Output.ReplaceLineEndings("\n").Split('\n');
        Assert.Equal(3, lines.Length);
        Assert.True(DiffHeader.IsMatch(lines[0]), run.Describe());
        Assert.Equal("- no changed C# files in the solution", lines[1]);
        Assert.Equal(string.Empty, lines[2]);
    }
}
