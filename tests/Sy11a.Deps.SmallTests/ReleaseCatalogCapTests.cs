using System.Globalization;
using Sy11a.Deps.Mirror;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The per-source problem cap of the release catalog reader (review 869-r2): exactly 100 problems kept, the 101st dropped,
/// and one closing line. Pure: the problem list is built in memory.
/// </summary>
public sealed class ReleaseCatalogCapTests
{
    private const string SourceId = "dotnet-releases-10.0";

    private const string ClosingLine = "dotnet-releases-10.0: unreadable: more problems not listed";

    private static string Line(string source, int number)
        => string.Create(CultureInfo.InvariantCulture, $"{source}: unreadable: member {number}");

    private static void AddOwn(List<string> problems, int count)
    {
        for (int i = 0; i < count; i++)
        {
            problems.Add(Line(SourceId, i));
        }
    }

    [Fact]
    public void Ninety_nine_problems_of_a_source_are_not_capped_and_add_nothing()
    {
        List<string> problems = [];
        AddOwn(problems, 99);

        bool capped = ReleaseCatalogReader.Capped(problems, 0, SourceId);

        Assert.False(capped);
        Assert.Equal(99, problems.Count);
    }

    [Fact]
    public void Exactly_one_hundred_problems_are_capped_with_the_closing_line_last()
    {
        List<string> problems = [];
        AddOwn(problems, ReleaseCatalogReader.MaxProblemsPerSource);

        bool capped = ReleaseCatalogReader.Capped(problems, 0, SourceId);

        Assert.True(capped);
        Assert.Equal(101, problems.Count);
        Assert.Equal(Line(SourceId, 0), problems[0], StringComparer.Ordinal);
        Assert.Equal(Line(SourceId, 99), problems[99], StringComparer.Ordinal);
        Assert.Equal(ClosingLine, problems[100], StringComparer.Ordinal);
    }

    [Fact]
    public void A_capped_source_asked_again_adds_no_second_closing_line()
    {
        List<string> problems = [];
        AddOwn(problems, ReleaseCatalogReader.MaxProblemsPerSource);
        Assert.True(ReleaseCatalogReader.Capped(problems, 0, SourceId));

        bool again = ReleaseCatalogReader.Capped(problems, 0, SourceId);

        Assert.True(again);
        Assert.Equal(101, problems.Count);
        Assert.Equal(1, problems.Count(p => string.Equals(p, ClosingLine, StringComparison.Ordinal)));
    }

    [Fact]
    public void A_reader_that_stops_on_the_cap_keeps_one_hundred_problems_and_drops_the_hundred_and_first()
    {
        List<string> problems = [];
        List<string> candidates = [];
        for (int i = 0; i < 150; i++)
        {
            candidates.Add(Line(SourceId, i));
        }

        foreach (string candidate in candidates)
        {
            if (ReleaseCatalogReader.Capped(problems, 0, SourceId))
            {
                break;
            }

            problems.Add(candidate);
        }

        // The cap is checked after the 100th line is added, on the next entry; the closing line follows the 100 lines.
        Assert.Equal(101, problems.Count);
        Assert.Equal(candidates.Take(100), problems.Take(100), StringComparer.Ordinal);
        Assert.Equal(ClosingLine, problems[100], StringComparer.Ordinal);
        Assert.DoesNotContain(Line(SourceId, 100), problems, StringComparer.Ordinal);
        Assert.DoesNotContain(Line(SourceId, 149), problems, StringComparer.Ordinal);
        Assert.Empty(problems.Intersect(candidates.Skip(100), StringComparer.Ordinal));
    }

    [Fact]
    public void Problems_of_another_source_before_the_start_do_not_count()
    {
        List<string> problems = [];
        for (int i = 0; i < 120; i++)
        {
            problems.Add(Line("dotnet-releases-9.0", i));
        }

        int before = problems.Count;
        AddOwn(problems, 30);

        bool capped = ReleaseCatalogReader.Capped(problems, before, SourceId);

        Assert.False(capped);
        Assert.Equal(150, problems.Count);
    }

    [Fact]
    public void A_hundred_own_problems_after_another_source_are_capped_with_one_line()
    {
        List<string> problems = [];
        for (int i = 0; i < 120; i++)
        {
            problems.Add(Line("dotnet-releases-9.0", i));
        }

        int before = problems.Count;
        AddOwn(problems, ReleaseCatalogReader.MaxProblemsPerSource);

        bool capped = ReleaseCatalogReader.Capped(problems, before, SourceId);

        Assert.True(capped);
        Assert.Equal(221, problems.Count);
        Assert.Equal(ClosingLine, problems[^1], StringComparer.Ordinal);
    }
}
