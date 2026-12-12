using System.Globalization;
using Sy11a.Docs.Rules;
using Sy11a.Gate;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The order of the findings in the report (case 0009 R-002): rule id, then path, then line, then column, all ordinal.
/// </summary>
public sealed class FindingOrderTests
{
    private static readonly string[] _messagesByEnd = ["shorter", "longer", "wide"];

    private static readonly string[] _messagesOrdinal = ["B", "a", "b"];

    private static Finding FindingOf(string ruleId, string path, int line, int column, string message = "m")
        => new(ruleId, "error", message, path, line, column, line, column, [], []);

    // A key is rule|path|line|column, the form Keys writes.
    private static Finding FindingOfKey(string key)
    {
        string[] parts = key.Split('|');
        return FindingOf(parts[0], parts[1], int.Parse(parts[2], CultureInfo.InvariantCulture), int.Parse(parts[3], CultureInfo.InvariantCulture));
    }

    private static string[] Keys(IEnumerable<Finding> findings)
        => [.. findings.Select(finding => string.Create(CultureInfo.InvariantCulture, $"{finding.RuleId}|{finding.Path}|{finding.StartLine}|{finding.StartColumn}"))];

    [Fact]
    public void Sort_NoFindings_IsEmpty()
        => Assert.Empty(FindingOrder.Sort([]));

    // The first key sorts before the second; the finding of the second goes in first.
    [Theory]
    // Sort_OrdersByRuleIdFirst
    [InlineData("SYD0002|z.md|9|9", "SYD0010|a.md|1|1")]
    // Sort_ComparesPathsOrdinalSoUpperCaseComesBeforeLowerCase
    [InlineData("SYD0001|B.md|1|1", "SYD0001|a.md|1|1")]
    // Sort_ComparesRuleIdsOrdinal: ordinal puts an upper-case letter before a lower-case one, a culture comparison does not
    [InlineData("SYDB|a|1|1", "SYDa|a|1|1")]
    // Sort_OrdersTheLinesAsNumbersNotAsText
    [InlineData("SYD0001|a.md|9|1", "SYD0001|a.md|10|1")]
    // Sort_BreaksTheTieOfOneLineByColumn
    [InlineData("SYD0001|a.md|3|4", "SYD0001|a.md|3|12")]
    public void Sort_OrdersTwoFindingsByTheFirstKeyThatDiffers(string first, string second)
    {
        IReadOnlyList<Finding> sorted = FindingOrder.Sort([FindingOfKey(second), FindingOfKey(first)]);

        Assert.Equal([first, second], Keys(sorted), StringComparer.Ordinal);
    }

    [Fact]
    public void Sort_AMixedListGivesTheSameOrderWhateverTheInput()
    {
        Finding[] input =
        [
            FindingOf("SYD0002", "b.md", 1, 1),
            FindingOf("SYD0001", "b.md", 2, 1),
            FindingOf("SYD0001", "a.md", 5, 7),
            FindingOf("SYD0001", "a.md", 5, 2),
            FindingOf("SYD0001", "a.md", 1, 9),
        ];
        string[] expected = ["SYD0001|a.md|1|9", "SYD0001|a.md|5|2", "SYD0001|a.md|5|7", "SYD0001|b.md|2|1", "SYD0002|b.md|1|1"];

        Assert.Equal(expected, Keys(FindingOrder.Sort(input)), StringComparer.Ordinal);
        Assert.Equal(expected, Keys(FindingOrder.Sort(input.Reverse())), StringComparer.Ordinal);
    }

    [Fact]
    public void Sort_BreaksTheTieOfOneStartByEndLineThenEndColumn()
    {
        Finding wide = FindingOf("SYD0001", "a.md", 1, 1) with { EndLine = 5, EndColumn = 1, Message = "wide" };
        Finding longer = FindingOf("SYD0001", "a.md", 1, 1) with { EndLine = 2, EndColumn = 9, Message = "longer" };
        Finding shorter = FindingOf("SYD0001", "a.md", 1, 1) with { EndLine = 2, EndColumn = 3, Message = "shorter" };

        Assert.Equal(_messagesByEnd, FindingOrder.Sort([wide, longer, shorter]).Select(finding => finding.Message), StringComparer.Ordinal);
        Assert.Equal(_messagesByEnd, FindingOrder.Sort([shorter, longer, wide]).Select(finding => finding.Message), StringComparer.Ordinal);
    }

    [Fact]
    public void Sort_BreaksTheLastTieByMessageOrdinal()
    {
        IReadOnlyList<Finding> sorted = FindingOrder.Sort([FindingOf("SYD0001", "a.md", 1, 1, "b"), FindingOf("SYD0001", "a.md", 1, 1, "B"), FindingOf("SYD0001", "a.md", 1, 1, "a")]);

        Assert.Equal(_messagesOrdinal, sorted.Select(finding => finding.Message), StringComparer.Ordinal);
    }

    [Fact]
    public void Sort_FindingsEqualInEveryKeyKeepTheirInputOrder()
    {
        Finding first = FindingOf("SYD0001", "a.md", 1, 1, "same");
        Finding second = first with { Level = "warning" };

        IReadOnlyList<Finding> sorted = FindingOrder.Sort([first, second]);

        Assert.Same(first, sorted[0]);
        Assert.Same(second, sorted[1]);
    }
}
