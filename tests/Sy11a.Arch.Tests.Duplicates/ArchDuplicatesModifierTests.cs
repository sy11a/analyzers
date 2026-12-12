using System.Globalization;

namespace Sy11a.Arch.Tests;

/// <summary>
/// SYA1201 for an attribute table that runs into its method's modifiers, end to end (#373, #710, 0004 R-040a): two test
/// classes with the same <c>[Theory]</c> table, through the real jscpd. Reuses the fixture helpers of <see cref="ArchDuplicatesTests"/>.
/// </summary>
/// <remarks>
/// Measured with the pinned jscpd (min 50 tokens, <c>--ignore-identifiers --ignore-literals</c>): the table alone (<c>[Theory]</c>,
/// <c>[Trait("k")]</c>, five <c>[Case]</c> rows) is 49 tokens and no clone. With <c>public</c> before differing keywords
/// (<c>void</c> / <c>static</c>) the clone is exactly 50 tokens and ends with <c>public</c>; with <c>public void Given_y</c> before a
/// differing <c>&lt;</c> it is 52 tokens and ends with the method's name. Both clones are jscpd's, at or over its 50 tokens; neither
/// is a finding, because only the tokens outside declaration-only syntax count toward the minimum: 0 and 2 (#710).
/// </remarks>
public sealed class ArchDuplicatesModifierTests
{
    private const string Attributes =
        "using System;\n\nnamespace App\n{\n"
        + "    [AttributeUsage(AttributeTargets.Method)]\n    public sealed class TheoryAttribute : Attribute\n    {\n    }\n\n"
        + "    [AttributeUsage(AttributeTargets.Method)]\n    public sealed class TraitAttribute(string name) : Attribute\n    {\n        public string Name { get; } = name;\n    }\n\n"
        + "    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]\n    public sealed class CaseAttribute(string name, int value) : Attribute\n    {\n"
        + "        public string Name { get; } = name;\n\n        public int Value { get; } = value;\n    }\n}\n";

    // The base side: the table before `public void`, after a method whose last token (`}`) differs from the other side's (`;`).
    private static string One { get; } = Cases(
        "One",
        "        public int Seed() { return 1; }\n",
        "        public void Given_x(string tool, int toolExit)\n        {\n            System.Console.WriteLine(tool + toolExit);\n        }\n");

    private static string Cases(string className, string before, string method)
    {
        string rows = string.Concat(Enumerable.Range(1, 5).Select(static i => string.Create(CultureInfo.InvariantCulture, $"        [Case(\"t{i}\", {i})]\n")));
        return $"namespace App\n{{\n    public class {className}\n    {{\n{before}\n        [Theory]\n        [Trait(\"k\")]\n{rows}{method}    }}\n}}\n";
    }

    // The changed side: the same table after a constant, so the clone starts at `[Theory]` on both sides.
    private static string Two(string method)
        => Cases("Two", "        private const string Prefix = \"x\";\n", method);

    private static async Task<string> ChangeAsync(TempDirectory directory, string method)
    {
        string solution = await DuplicatesRepository.BaseAsync(directory, ("App/Attributes.cs", Attributes), ("App/One.cs", One));
        await DuplicatesRepository.ChangeAsync(directory, ("App/Two.cs", Two(method)));
        return solution;
    }

    [Fact]
    public async Task Affected_ATableThatReachesFiftyTokensOnlyWithTheMethodsModifierIsNotAFindingButFullListsItAsync()
    {
        using TempDirectory directory = new();
        string solution = await ChangeAsync(
            directory,
            "        public static bool Given_y(string reasonClass, int expectedCount)\n        {\n            return (Prefix + reasonClass).Length > expectedCount;\n        }\n");

        // The clone is real: --full lists it on the row of Two.cs's [Theory] line; its logic-token count (0), not jscpd's threshold, keeps it out of the findings.
        await ArchDuplicatesTests.AssertNotAFindingButFullListsAsync(directory, solution, ArchDuplicatesTests.TwoStartingAt(directory, "[Theory]"));
    }

    [Fact]
    public async Task Affected_TheSameTableThatRunsIntoTheReturnTypeAndNameIsNotAFindingUnderFiftyLogicTokensAsync()
    {
        using TempDirectory directory = new();
        string solution = await ChangeAsync(
            directory,
            "        public void Given_y<T>(T reasonClass, int expectedCount)\n        {\n            System.Console.WriteLine(Prefix + reasonClass + expectedCount);\n        }\n");

        // jscpd's clone is 52 tokens, but only `void Given_y` lies outside declaration-only syntax: 2 logic tokens (#710).
        await ArchDuplicatesTests.AssertNotAFindingButFullListsAsync(directory, solution, ArchDuplicatesTests.TwoStartingAt(directory, "[Theory]"));
    }
}
