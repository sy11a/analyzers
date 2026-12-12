using System.Globalization;
using static Sy11a.Arch.Tests.DuplicatesRepository;

namespace Sy11a.Arch.Tests;

/// <summary>
/// SYA1201 and the Type 3 advisory list for renamed files, end to end (#728, #573): <c>check --affected</c> follows renames
/// (<c>git diff -M</c>), so a moved file contributes only its edited head lines, under its new path. An unstaged plain <c>mv</c> pairs as a rename too (#731,
/// through a temporary index); below 50% similarity the new file stays whole-file (fail-closed). The command tree runs in this process with the repository as
/// the current directory (so coverage sees <c>CheckAffectedRun</c>), with the real jscpd; hence the non-parallel collection. Reuses the
/// fixture helpers of <see cref="ArchDuplicatesTests"/>.
/// </summary>
[Collection(CurrentDirectoryCollection.Name)]
public sealed class ArchDuplicatesRenameTests
{
    private const string AdvisoryHeading = "Advisory: Type 3 clones in changed lines";

    private const string Usings = "using System.Collections.Generic;\n\nnamespace App\n{\n";

    private const string MarkerLine = "        public int Marker() { return _marker; }";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The fixture's paths: where a rename moves a file to, the method's file, and the copy's file.
    private const string Moved = "App/Moved.cs";

    private const string Orders = "App/Orders.cs";

    private const string PricingPath = "App/Pricing.cs";

    private const string SalesOrders = "App/Sales/Orders.cs";

    private const string Ledger = "App/Sales/Ledger.cs";

    private const string BillingPath = "App/Billing.cs";

    private const string StructuralHeading = "Advisory: structural candidates";

    // A constant of 60 distinct lines git weighs for the rename similarity. jscpd does not read the verbatim string as one literal: it
    // tokenizes the lines as words, so the notes clone themselves shifted by one line (measured with the pinned jscpd). Where the notes
    // survive a rename unedited, that clone is one more existing clone that must not fire.
    private static string NotesText { get; } =
        "        private const string Text = @\"\n"
        + string.Concat(Enumerable.Range(1, 60).Select(static i => string.Create(CultureInfo.InvariantCulture, $"            Line {i} of the notes text that git counts toward the rename similarity.\n")))
        + "\";\n";

    // A class with no clone of the method: the notes constant and a member that reads it.
    private static string Notes(string extraMembers = "")
        => Usings + "    public class Notes\n    {\n" + NotesText + "\n        public int Length() { return Text.Length; }\n" + extraMembers + "    }\n}\n";

    // A Type 2 copy of the method in Orders.cs: the existing clone of most cases.
    private static string Pricing() => ArchDuplicatesTests.Copy("Pricing", ArchDuplicatesTests.RenamedMethod);

    private static string Edited(string original, string from, string to)
    {
        string edited = original.Replace(from, to, StringComparison.Ordinal);
        Assert.NotEqual(original, edited, StringComparer.Ordinal);
        return edited;
    }

    private const string SquarePath = "App/Square.cs";

    private static string Square()
    {
        return "namespace App\n{\n    public class Square : IShape\n    {\n        public double Area() { return 4.0; }\n\n"
            + "        public double Perimeter() { return 8.0; }\n\n        public string Name() { return \"square\"; }\n    }\n}\n";
    }

    // Square and Circle: two implementations of IShape that share three of four member names (0.75); they are too short to clone
    // each other.
    private const string ShapeSource = "namespace App\n{\n    public interface IShape\n    {\n        double Area();\n    }\n}\n";

    private const string CircleSource = "namespace App\n{\n    public class Circle : IShape\n    {\n        public double Radius() { return 1.0; }\n\n"
        + "        public double Area() { return 3.0; }\n\n        public double Perimeter() { return 6.0; }\n\n        public string Name() { return \"circle\"; }\n    }\n}\n";

    // The structural-candidates section of the advisory output, to the end of the output.
    private static string StructuralSection(Outcome outcome)
    {
        int heading = outcome.Run.Output.IndexOf(StructuralHeading, StringComparison.Ordinal);
        Assert.True(heading >= 0, outcome.Run.Describe());
        return outcome.Run.Output[heading..];
    }

    private static async Task<Outcome> MovePricingAsync(RenameFixture fixture, string? content = null, bool paired = true)
    {
        await fixture.RenameAllAsync([(PricingPath, Moved, content)], paired);
        return await fixture.AffectedAsync();
    }

    // Orders.cs moves to Sales/Orders.cs unchanged, and a new Pricing.cs copies its method.
    private static async Task<Outcome> MoveOrdersAndCopyThemAsync(RenameFixture fixture)
    {
        await fixture.RenameAllAsync([(Orders, SalesOrders, null)], paired: true, (PricingPath, Pricing()));
        return await fixture.AffectedAsync();
    }

    private static void AssertClean(Outcome outcome)
    {
        Assert.True(outcome.Run.ExitCode is 0, outcome.Run.Describe());
        Assert.Empty(outcome.Findings);
    }

    // The one SYA1201 finding: on `uri`, naming `other`, and (when set) starting at the line of `startFragment`.
    private static SarifResult AssertFinding(RenameFixture fixture, Outcome outcome, string uri, string other, string? startFragment = null)
    {
        Assert.True(outcome.Run.ExitCode is 1, outcome.Run.Describe());
        SarifResult finding = Assert.Single(outcome.Findings);
        Assert.Equal(uri, finding.ArtifactPath);
        Assert.StartsWith($"duplicate of {other}:", finding.Message, StringComparison.Ordinal);
        if (startFragment is not null)
        {
            Assert.Equal(CheckFixtures.LineOf(fixture.Repository.Combine(uri), startFragment), finding.Line);
        }

        return finding;
    }

    [Fact]
    public async Task Affected_APureRenameOfAFileWithAnExistingCloneIsNotAFindingAsync()
    {
        using RenameFixture fixture = await RenameFixture.CreateAsync((PricingPath, Pricing()));

        AssertClean(await MovePricingAsync(fixture));

        // The clone is real: --full lists it under the new path, so the rename detection, not jscpd, keeps it out of the findings.
        CommandRun full = await WorkspaceRunner.RunInAsync(fixture.Repository.Path, Token, "check", "--full", fixture.Solution, "-o", fixture.NextSarif());
        Assert.True(full.ExitCode is 0, full.Describe());
        Assert.Contains(ArchDuplicatesTests.DuplicatesHeading, full.Output, StringComparison.Ordinal);
        Assert.Contains(Moved + ":", full.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Affected_ARenameWithAnEditOutsideTheExistingCloneIsNotAFindingAsync()
    {
        using RenameFixture fixture = await RenameFixture.CreateAsync((PricingPath, Pricing()));

        AssertClean(await MovePricingAsync(fixture, Edited(Pricing(), MarkerLine, "        public int Marker() { return _marker + 1; }")));
    }

    [Fact]
    public async Task Affected_ARenameWithAnEditInsideTheExistingCloneIsAFindingOnTheNewPathAsync()
    {
        using RenameFixture fixture = await RenameFixture.CreateAsync((PricingPath, Pricing()));

        // A literal inside the method: the clone stays (--ignore-literals) and now covers an edited line.
        Outcome outcome = await MovePricingAsync(fixture, Edited(Pricing(), "decimal.Round(gross, 2)", "decimal.Round(gross, 3)"));

        _ = AssertFinding(fixture, outcome, Moved, Orders, "public decimal Sum(");
    }

    [Fact]
    public async Task Affected_ARenameWhoseEditCreatesATypeOneCloneIsAFindingOnTheRenamedSideAsync()
    {
        using RenameFixture fixture = await RenameFixture.CreateAsync(("App/Notes.cs", Notes()));
        await fixture.RenameAllAsync([("App/Notes.cs", Moved, Notes("\n" + DuplicatesRepository.OriginalMethod + "\n"))]);

        // One finding: the new method. The notes' own clone lies in unedited lines of the moved file and stays quiet.
        SarifResult finding = AssertFinding(fixture, await fixture.AffectedAsync(), Moved, Orders, "public decimal Total(");
        Assert.Contains("Type 1", finding.Message, StringComparison.Ordinal);

        // The guard of that quiet: jscpd does report the notes clone inside the moved file (a tokenizer quirk, see NotesText), so the test
        // fails if a jscpd update drops it, instead of passing for the wrong reason.
        CommandRun full = await WorkspaceRunner.RunInAsync(fixture.Repository.Path, Token, "check", "--full", fixture.Solution, "-o", fixture.NextSarif());
        Assert.True(full.ExitCode is 0, full.Describe());
        ArchDuplicatesTests.AssertListedRow(full, "| Type 2 | 826 | 59 | App/Moved.cs:8-66 | App/Moved.cs:9-67 |");
    }

    [Fact]
    public async Task Affected_ANewFileThatCopiesAMovedFileIsAFindingOnTheNewFileNamingTheNewPathAsync()
    {
        using RenameFixture fixture = await RenameFixture.CreateAsync();

        _ = AssertFinding(fixture, await MoveOrdersAndCopyThemAsync(fixture), PricingPath, SalesOrders, "public decimal Sum(");
    }

    [Fact]
    public async Task Affected_ANewFileThatCopiesAMovedFileWithAnExistingCloneIsOneFindingAndTheMoveAddsNoneAsync()
    {
        // Billing.cs is unchanged and is a Type 1 copy of Orders.cs, so they already clone each other. With rename detection that clone stays quiet under the new path; with
        // whole-file lines Sales/Orders.cs would add a second finding, and the single finding below would fail. jscpd matches the new copy
        // against the first file it stored, Billing.cs, so the finding names that one.
        using RenameFixture fixture = await RenameFixture.CreateAsync((BillingPath, DuplicatesRepository.Orders()));

        _ = AssertFinding(fixture, await MoveOrdersAndCopyThemAsync(fixture), PricingPath, BillingPath, "public decimal Sum(");
    }

    [Fact]
    public async Task Affected_AMoveBelowFiftyPercentSimilarityStaysWholeFileAndItsExistingCloneIsAFindingAsync()
    {
        // The base file carries the notes constant besides the clone; the moved file drops it, so git keeps well under half of it.
        using RenameFixture fixture = await RenameFixture.CreateAsync((PricingPath, Edited(Pricing(), MarkerLine, NotesText + "\n" + MarkerLine)));

        _ = AssertFinding(fixture, await MovePricingAsync(fixture, Pricing(), paired: false), Moved, Orders, "public decimal Sum(");
    }

    [Fact]
    public async Task Affected_AnUnstagedPlainMoveOfAFileWithAnExistingCloneIsNotAFindingAsync()
    {
        using RenameFixture fixture = await RenameFixture.CreateAsync((PricingPath, Pricing()));
        await fixture.PlainMoveAsync(PricingPath, Moved);

        AssertClean(await fixture.AffectedAsync());
    }

    [Fact]
    public async Task Affected_APureRenameOfANearCopyIsNoTypeThreeAdvisoryRowAsync()
    {
        string near = Edited(DuplicatesRepository.OriginalMethod, "count++;\n", "count++;\n                subtotal += 0.01m;\n");
        using RenameFixture fixture = await RenameFixture.CreateAsync(("App/Near.cs", ArchDuplicatesTests.Copy("Near", near)));
        await fixture.RenameAllAsync([("App/Near.cs", Moved, null)]);

        Outcome outcome = await fixture.AffectedAsync();

        AssertClean(outcome);
        int heading = outcome.Run.Output.IndexOf(AdvisoryHeading, StringComparison.Ordinal);
        Assert.True(heading >= 0, outcome.Run.Describe());
        string section = outcome.Run.Output[heading..];
        Assert.Contains("No Type 3 clones in changed lines.", section, StringComparison.Ordinal);
        Assert.DoesNotContain(Moved, section, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Affected_RenamesPastDiffRenameLimitStayWholeFileAndTheirExistingCloneIsAFindingAsync()
    {
        using RenameFixture fixture = await RenameFixture.CreateAsync((PricingPath, Pricing()));

        // Two edited (inexact) renames with different base names (git pairs same-named files before it counts the limit): git pairs them
        // by default, and with `diff.renameLimit 1` it pairs neither (the guards check both).
        (string From, string To, string? Content)[] moves =
        [
            (Orders, Ledger, "// moved\n" + DuplicatesRepository.Orders()),
            (PricingPath, Moved, "// moved\n" + Pricing()),
        ];
        await fixture.RenameAllAsync(moves);
        await fixture.LimitRenameDetectionAsync(moves);

        // Past the limit both new files are whole-file, so the clone they already had fires.
        SarifResult finding = AssertFinding(fixture, await fixture.AffectedAsync(), Moved, Ledger, "public decimal Sum(");
        Assert.Contains("Type 2", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Affected_APureRenameOfATypeAddsNoStructuralCandidateAsync()
    {
        using RenameFixture fixture = await RenameFixture.CreateAsync(("App/Shape.cs", ShapeSource), ("App/Circle.cs", CircleSource), (SquarePath, Square()));
        await fixture.RenameAllAsync([(SquarePath, Moved, null)]);

        Outcome outcome = await fixture.AffectedAsync();

        AssertClean(outcome);
        Assert.Contains("No candidates above the threshold.", StructuralSection(outcome), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Affected_ARenameWithAnEditOnAMemberLineMakesTheTypeAStructuralCandidateUnderTheNewPathAsync()
    {
        using RenameFixture fixture = await RenameFixture.CreateAsync(("App/Shape.cs", ShapeSource), ("App/Circle.cs", CircleSource), (SquarePath, Square()));
        await fixture.RenameAllAsync([(SquarePath, Moved, Edited(Square(), "return 4.0;", "return 9.0;"))]);

        Outcome outcome = await fixture.AffectedAsync();

        // Square shares IShape with Circle and 3 of the 4 member names (Area, Perimeter, Name; Circle adds Radius).
        AssertClean(outcome);
        string[] rows = [.. StructuralSection(outcome).Split('\n').Where(static line => line.StartsWith("| 0.", StringComparison.Ordinal))];
        string row = Assert.Single(rows);
        Assert.Equal("| 0.750 | Square (App/Moved.cs) | Circle (App/Circle.cs) |", row.TrimEnd());
    }

    private sealed record Outcome(CommandRun Run, SarifResult[] Findings);

    /// <summary>
    /// A one-project repository whose <c>main</c> holds Orders.cs (the method) and the given files, a SARIF directory outside it, and the
    /// in-process <c>check</c> runs against it.
    /// </summary>
    private sealed class RenameFixture : IDisposable
    {
        private readonly TempDirectory _outside = new();

        private int _runs;

        private RenameFixture()
        {
        }

        public TempDirectory Repository { get; } = new();

        public string Solution { get; private set; } = string.Empty;

        public static async Task<RenameFixture> CreateAsync(params (string Name, string Content)[] files)
        {
            RenameFixture fixture = new();
            fixture.Solution = await DuplicatesRepository.BaseAsync(fixture.Repository, [(Orders, DuplicatesRepository.Orders()), .. files]);
            return fixture;
        }

        /// <summary>
        /// On a branch cut from <c>main</c>: <c>git mv</c> of each move, then its content over the moved file (when set) and
        /// <paramref name="added"/>, committed. The guard checks how git sees it: renames (R&lt;score&gt;) when <paramref name="paired"/>,
        /// else deletions plus additions.
        /// </summary>
        public async Task RenameAllAsync((string From, string To, string? Content)[] moves, bool paired = true, params (string Name, string Content)[] added)
        {
            _ = await DuplicatesRepository.GitAsync(Repository.Path, "checkout", "-q", "-b", "change");
            foreach ((string from, string to, string? content) in moves)
            {
                _ = Directory.CreateDirectory(Path.GetDirectoryName(Repository.Combine(to))!);
                _ = await DuplicatesRepository.GitAsync(Repository.Path, "mv", from, to);
                if (content is not null)
                {
                    _ = Repository.WriteFile(to, content);
                }
            }

            foreach ((string name, string text) in added)
            {
                _ = Repository.WriteFile(name, text);
            }

            await DuplicatesRepository.CommitAsync(Repository.Path, "change");
            await AssertGitPairingAsync(Repository.Path, ToPairs(moves), paired);
        }

        /// <summary>
        /// <c>git config diff.renameLimit 1</c>, then the guard that git pairs none of <paramref name="moves"/> any more: with two or
        /// more inexact renames the detection matrix is over the limit, so each one reads as a deletion plus an addition.
        /// </summary>
        public async Task LimitRenameDetectionAsync(params (string From, string To, string? Content)[] moves)
        {
            Assert.True(moves.Length >= 2, "the limit of 1 applies from two inexact renames on");
            _ = await DuplicatesRepository.GitAsync(Repository.Path, "config", "diff.renameLimit", "1");
            await AssertGitPairingAsync(Repository.Path, ToPairs(moves), paired: false);
        }

        /// <summary>
        /// On a branch cut from <c>main</c>: a plain file move, neither staged nor committed, so the new path is untracked.
        /// </summary>
        public async Task PlainMoveAsync(string from, string to)
        {
            _ = await DuplicatesRepository.GitAsync(Repository.Path, "checkout", "-q", "-b", "change");
            File.Move(Repository.Combine(from), Repository.Combine(to));
            string status = (await DuplicatesRepository.GitAsync(Repository.Path, "status", "--porcelain", "--untracked-files=all")).Output;
            Assert.Contains("?? " + to, status, StringComparison.Ordinal);
        }

        public async Task<Outcome> AffectedAsync()
        {
            string sarif = NextSarif();
            CommandRun run = await WorkspaceRunner.RunInAsync(Repository.Path, Token, "check", "--affected", "--base", "main", Solution, "-o", sarif);
            return new Outcome(run, await ArchDuplicatesTests.Sya1201Async(sarif));
        }

        public void Dispose()
        {
            Repository.Dispose();
            _outside.Dispose();
        }

        private static (string From, string To)[] ToPairs((string From, string To, string? Content)[] moves)
            => [.. moves.Select(static move => (move.From, move.To))];

        public string NextSarif() => _outside.Combine(string.Create(CultureInfo.InvariantCulture, $"check-{++_runs}.sarif"));
    }
}
