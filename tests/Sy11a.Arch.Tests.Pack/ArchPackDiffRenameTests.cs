using System.Text.RegularExpressions;

namespace Sy11a.Arch.Tests;

/// <summary>
/// <c>sy11a-arch pack --diff</c> for renamed files (#730): the changed lines follow <c>git diff -M</c>, so a file moved with <c>git mv</c> counts by its edited
/// head lines under its new path, and a pure rename keeps its path in the touched set. Past <c>diff.renameLimit</c> the new path stays whole-file
/// (fail-closed). A real child process with the real jscpd, as <see cref="ArchPackDiffTests"/>; each fixture first asserts how git sees the change.
/// </summary>
public sealed class ArchPackDiffRenameTests
{
    private const string Moved = "App/Moved.cs";

    private const string MovedToo = "App/MovedToo.cs";

    private const string PricingPath = "App/Pricing.cs";

    private const string BillingPath = "App/Billing.cs";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // A near copy of the method of Orders (one added statement) in a class with the same member name and interface: a Type 3 clone and a
    // structural candidate, the shape of the advisory list.
    private static string Near(string className)
    {
        string method = DuplicatesRepository.OriginalMethod.Replace("count++;\n", "count++;\n                subtotal += 0.01m;\n", StringComparison.Ordinal);
        return $"using System.Collections.Generic;\n\nnamespace App\n{{\n    public class {className} : ICalculator\n    {{\n{method}\n    }}\n}}\n";
    }

    // The files of the base: Orders.cs holds the method; the given classes hold near copies of it, so each has an existing Type 3 clone.
    private static (string Name, string Content)[] BaseWithNearCopies(params (string Path, string ClassName)[] copies)
    {
        string orders = DuplicatesRepository.Orders().Replace("public class OrderCalculator", "public class OrderCalculator : ICalculator", StringComparison.Ordinal);
        (string Name, string Content)[] copyFiles = [.. copies.Select(static copy => (copy.Path, Near(copy.ClassName)))];
        return [("architecture.yaml", ArchPackDiffTests.DebtManifest), ("App/Orders.cs", orders), ("App/ICalculator.cs", "namespace App\n{\n    public interface ICalculator\n    {\n    }\n}\n"), .. copyFiles];
    }

    private static string Edited(string original, string from, string to)
    {
        string edited = original.Replace(from, to, StringComparison.Ordinal);
        Assert.NotEqual(original, edited, StringComparer.Ordinal);
        return edited;
    }

    // `git mv`, then the content (when set) over the moved file, committed on a branch cut from main. The guard checks how git sees it.
    private static async Task MoveAsync(TempDirectory directory, string from, string to, string? content, bool paired)
    {
        _ = await DuplicatesRepository.GitAsync(directory.Path, "checkout", "-q", "-b", "change");
        _ = await DuplicatesRepository.GitAsync(directory.Path, "mv", from, to);
        if (content is not null)
        {
            _ = directory.WriteFile(to, content);
        }

        await DuplicatesRepository.CommitAsync(directory.Path, "change");
        await DuplicatesRepository.AssertGitPairingAsync(directory.Path, [(from, to)], paired);
    }

    private static async Task<CommandRun> PackAsync(TempDirectory directory, string solution)
    {
        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "--diff", "--base", "main", "--target", solution);
        Assert.True(run.ExitCode is 0, run.Describe());
        return run;
    }

    private static string[] Section(CommandRun run, string heading)
        => [.. run.Output.ReplaceLineEndings("\n").Split('\n').SkipWhile(line => line != heading).Skip(1).TakeWhile(static line => !line.StartsWith("## ", StringComparison.Ordinal))];

    // The advisory lines that name the path: the clone rows and the structural candidates.
    private static string[] AdvisoryNaming(CommandRun run, string path)
        => [.. Section(run, "## Advisory").Where(line => line.Contains(path, StringComparison.Ordinal))];

    [Fact]
    public async Task PackDiff_APureRenameOfAFileWithAnExistingCloneListsNoCloneAndNoCandidateButKeepsTheFileTouchedAsync()
    {
        using TempDirectory directory = new();
        string solution = await DuplicatesRepository.BaseAsync(directory, BaseWithNearCopies((PricingPath, "Pricing")));
        await MoveAsync(directory, PricingPath, Moved, content: null, paired: true);

        CommandRun run = await PackAsync(directory, solution);

        Assert.Empty(AdvisoryNaming(run, Moved));
        Assert.Empty(AdvisoryNaming(run, PricingPath));
        Assert.DoesNotContain("- clone ", run.Output, StringComparison.Ordinal);
        Assert.Contains(Section(run, "## Rules"), static line => line.StartsWith("- App -> ", StringComparison.Ordinal));
        Assert.Contains(Section(run, "## Debt"), static line => line is "- App -> [L:Legacy] [migration] debt");
    }

    [Fact]
    public async Task PackDiff_AnEditInsideTheCloneOfARenamedFileIsListedOnTheNewPathOnlyAsync()
    {
        using TempDirectory directory = new();
        string solution = await DuplicatesRepository.BaseAsync(directory, BaseWithNearCopies((PricingPath, "Pricing")));
        string edited = Edited(Near("Pricing"), "subtotal += 0.01m;", "subtotal += 0.02m;");
        await MoveAsync(directory, PricingPath, Moved, edited, paired: true);

        CommandRun run = await PackAsync(directory, solution);

        Assert.Contains(Section(run, "## Advisory"), static line => line.StartsWith("- clone ", StringComparison.Ordinal) && line.Contains(Moved + ":", StringComparison.Ordinal));
        Assert.Empty(AdvisoryNaming(run, PricingPath));
    }

    [Fact]
    public async Task PackDiff_RenamesPastTheRenameLimitStayWholeFileAndTheirClonesAreListedAsync()
    {
        using TempDirectory directory = new();
        string solution = await DuplicatesRepository.BaseAsync(directory, BaseWithNearCopies((PricingPath, "Pricing"), (BillingPath, "Billing")));
        _ = await DuplicatesRepository.GitAsync(directory.Path, "config", "diff.renameLimit", "1");
        _ = await DuplicatesRepository.GitAsync(directory.Path, "checkout", "-q", "-b", "change");
        _ = await DuplicatesRepository.GitAsync(directory.Path, "mv", PricingPath, Moved);
        _ = await DuplicatesRepository.GitAsync(directory.Path, "mv", BillingPath, MovedToo);
        _ = directory.WriteFile(Moved, Edited(Near("Pricing"), "class Pricing", "class MovedPricing"));
        _ = directory.WriteFile(MovedToo, Edited(Near("Billing"), "class Billing", "class MovedBilling"));
        await DuplicatesRepository.CommitAsync(directory.Path, "change");

        // Git does not pair the two inexact renames: one deletion and one addition each, no rename.
        string status = (await DuplicatesRepository.GitAsync(directory.Path, "diff", "-M", "--name-status", "main")).Output;
        Assert.DoesNotMatch(@"(?m)^R\d+\t", status);
        foreach (string path in new[] { Moved, MovedToo })
        {
            Assert.Matches($"(?m)^A\t{Regex.Escape(path)}$", status);
        }

        CommandRun run = await PackAsync(directory, solution);

        foreach (string path in new[] { Moved, MovedToo })
        {
            Assert.NotEmpty(AdvisoryNaming(run, path));
        }

        // The whole-file new path is the clone's side; the other copy is a clone of it and a candidate beside Orders.
        Assert.Contains(Section(run, "## Advisory"), static line => line.StartsWith("- clone ", StringComparison.Ordinal) && line.Contains(Moved + ":", StringComparison.Ordinal));
    }
}
