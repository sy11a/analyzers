using System.Globalization;

namespace Sy11a.Arch.Tests;

/// <summary>
/// SYA1201 counts only the tokens outside declaration-only syntax toward the 50-token minimum, end to end (#710, 0004 R-040a): two
/// test classes with the same <c>[Theory]</c> head and 20 <c>[InlineData]</c> rows, through the real jscpd. Reuses the fixture helpers
/// of <see cref="ArchDuplicatesTests"/>.
/// </summary>
/// <remarks>
/// The rows alone are far over jscpd's own 50 tokens, so jscpd reports the clone and <c>--full</c> lists it; the logic-token count
/// decides whether it is a finding.
/// </remarks>
public sealed class ArchDuplicatesTheoryTableTests
{
    private const string Attributes =
        "using System;\n\nnamespace App\n{\n"
        + "    [AttributeUsage(AttributeTargets.Method)]\n    public sealed class TheoryAttribute : Attribute\n    {\n    }\n\n"
        + "    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]\n    public sealed class InlineDataAttribute(string name, int value) : Attribute\n    {\n"
        + "        public string Name { get; } = name;\n\n        public int Value { get; } = value;\n    }\n}\n";

    // A body of 50 or more logic tokens (63 with the signature after `public`).
    private const string LongBody =
        "        {\n            int total = 0;\n            for (int i = 0; i < toolExit; i++)\n            {\n"
        + "                total += tool.Length * i;\n                if (total > 100)\n                {\n                    total -= 7;\n                }\n            }\n\n"
        + "            System.Console.WriteLine(tool + total);\n        }\n";

    private static string Cases(string className, string before, string method, string after = "")
    {
        string rows = string.Concat(Enumerable.Range(1, 20).Select(static i => string.Create(CultureInfo.InvariantCulture, $"        [InlineData(\"t{i}\", {i})]\n")));
        return $"namespace App\n{{\n    public class {className}\n    {{\n{before}\n        [Theory]\n{rows}{method}{after}    }}\n}}\n";
    }

    // The base side: the table after a method whose last token (`}`) differs from the other side's (`;`).
    private static string One(string method) => Cases("One", "        public int Seed() { return 1; }\n", method);

    // The changed side: the same table after a constant, so the clone starts at `[Theory]` on both sides.
    private static string Two(string method, string after = "")
        => Cases("Two", "        private const string Prefix = \"x\";\n", method, after);

    private static async Task<string> ChangeAsync(TempDirectory directory, string oneMethod, string twoMethod, string twoAfter = "")
    {
        string solution = await DuplicatesRepository.BaseAsync(directory, ("App/Attributes.cs", Attributes), ("App/One.cs", One(oneMethod)));
        await DuplicatesRepository.ChangeAsync(directory, ("App/Two.cs", Two(twoMethod, twoAfter)));
        return solution;
    }

    [Fact]
    public async Task Affected_ATheoryHeadWithTwentyInlineDataRowsRepeatedInTwoFilesIsNotAFindingButFullListsItAsync()
    {
        using TempDirectory directory = new();

        // The same head on both sides; the bodies differ from their first token (`System` / `if`), so the clone ends at `{`.
        string solution = await ChangeAsync(
            directory,
            "        public void Given_x(string tool, int toolExit)\n        {\n            System.Console.WriteLine(tool + toolExit);\n        }\n",
            "        public void Given_y(string reasonClass, int expectedCount)\n        {\n            if (reasonClass.Length > expectedCount)\n            {\n                System.Console.WriteLine(Prefix);\n            }\n        }\n");

        // The clone is real: jscpd counts the rows and --full lists it on the row of Two.cs's [Theory] line; only its logic tokens stay under the minimum.
        await ArchDuplicatesTests.AssertNotAFindingButFullListsAsync(directory, solution, ArchDuplicatesTests.TwoStartingAt(directory, "[Theory]"));
    }

    [Fact]
    public async Task Affected_AMethodBodyCloneOfFiftyLogicTokensNextToInlineDataRowsIsAFindingAsync()
    {
        using TempDirectory directory = new();

        // The same method on both sides; after it, One closes the class and Two has one more member, so the clone ends with the method.
        string solution = await ChangeAsync(
            directory,
            "        public void Given_x(string tool, int toolExit)\n" + LongBody,
            "        public void Given_y(string tool, int toolExit)\n" + LongBody,
            "\n        public int Marker() { return Prefix.Length; }\n");

        // Measured with the pinned jscpd (min 50 tokens): the clone from `[Theory]` to the end of the method is 230 tokens (App/One.cs:7-41
        // against App/Two.cs:7-41), and a second one starts inside the rows, at the 14th [InlineData] (116 tokens, One.cs:21-42, Two.cs:21-43).
        // Each reaches the method body, so each is a finding on Two.cs, and --full lists both next to One.cs's own repeated rows.
        SarifResult[] findings = await ArchDuplicatesTests.AffectedFindingsAsync(directory, solution);
        Assert.All(findings, static finding => Assert.Equal("App/Two.cs", finding.ArtifactPath));
        string twoPath = directory.Combine("App", "Two.cs");
        Assert.Equal(
            [
                (CheckFixtures.LineOf(twoPath, "[Theory]"), "duplicate of App/One.cs:7-41 (230 tokens, Type 2); extract the shared code"),
                (CheckFixtures.LineOf(twoPath, "[InlineData(\"t14\", 14)]"), "duplicate of App/One.cs:21-42 (116 tokens, Type 2); extract the shared code"),
            ],
            [.. findings.OrderBy(static finding => finding.Line).Select(static finding => (finding.Line, finding.Message))]);
        Assert.Equal((7, 21), (CheckFixtures.LineOf(twoPath, "[Theory]"), CheckFixtures.LineOf(twoPath, "[InlineData(\"t14\", 14)]")));

        using TempDirectory outside = new();
        CommandRun full = await ArchTool.RunAsync(directory.Path, TestContext.Current.CancellationToken, "check", "--full", solution, "-o", outside.Combine("full.sarif"));
        Assert.True(full.ExitCode is 0, full.Describe());
        ArchDuplicatesTests.AssertListedRow(full, "| Type 2 | 230 | 35 | App/One.cs:7-41 | App/Two.cs:7-41 |");
        ArchDuplicatesTests.AssertListedRow(full, "| Type 2 | 116 | 22 | App/One.cs:21-42 | App/Two.cs:21-43 |");
    }
}
