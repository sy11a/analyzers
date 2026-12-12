using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The squash titles of this repository's own history against the conventional dialect (0010 R-030).
/// </summary>
public sealed class SquashTitleCorpusTests
{
    private const string ResourceName = "Sy11a.Git.Dialects.squash-titles.txt";

    // The fixture is `git log --first-parent --format=%s origin/master` of this repository, restricted to the subjects that
    // end in `(#N)` with N >= 22, with that last suffix stripped (a title that
    // was carried through two pull requests keeps its first `(#N)`). Pull requests #1 to #21 predate the convention (the title check
    // of #7 came before the rule was enforced) and are not part of the corpus.
    private static List<string> ReadTitles()
    {
        using Stream stream = typeof(SquashTitleCorpusTests).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The fixture " + ResourceName + " is not embedded.");
        using StreamReader reader = new(stream);

        List<string> titles = [];
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length > 0)
            {
                titles.Add(line);
            }
        }

        return titles;
    }

    [Fact]
    public void Every_squash_title_of_this_repository_is_a_conventional_title()
    {
        List<string> titles = ReadTitles();

        Assert.NotEmpty(titles);
        Assert.All(titles, static title => Assert.True(Dialects.IsConventionalTitle(title), title));
    }
}
