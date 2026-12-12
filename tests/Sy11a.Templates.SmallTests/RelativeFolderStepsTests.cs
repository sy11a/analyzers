using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sy11a.Templates.SmallTests;

/// <summary>
/// The <c>relativeFolder</c> symbol of every template (issue #465): the four regex steps that turn <c>projectDirectory|workingDirectory</c>
/// into the folder part of the namespace, pinned by content and order, and run here the way the template engine runs them (one
/// <see cref="Regex.Replace(string, string, string, RegexOptions, TimeSpan)"/> per step, in order) over folder names that are not identifiers.
/// A folder path with any part that is not an identifier gives no folder part at all, so the namespace is the RootNamespace alone: IDE0130
/// skips such folders, and a folder made into an identifier with <c>_</c> would fail CA1707.
/// </summary>
public sealed class RelativeFolderStepsTests
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(1);

    // In order: strip the project directory (or leave nothing outside it), leave nothing if any part (split on /, \ and .) is not an
    // identifier, then join with dots.
    private static readonly (string Regex, string Replacement)[] _steps =
    [
        (@"^(.+?)[/\\]?\|\1(?:[/\\](.*))?$", "$2"),
        (@"^.*\|.*$", string.Empty),
        (@"^.*(?:[^A-Za-z0-9_./\\]|(?:^|[./\\])(?:[0-9]|[./\\]|$)).*$", string.Empty),
        (@"[/\\]", "."),
    ];

    public static TheoryData<string> Templates { get; } = [.. TemplateTree.Names];

    // Each row: a template, the directoryPair the engine joins (project|PWD), and the folder part it must give.
    public static TheoryData<string, string, string> Folders { get; } = BuildFolders();

    private static TheoryData<string, string, string> BuildFolders()
    {
        (string Pair, string Expected)[] cases =
        [
            ("/w/Shop|/w/Shop", string.Empty),
            ("/w/Shop/|/w/Shop", string.Empty),
            ("/w/Shop|/w/Shop/Billing", "Billing"),
            ("/w/Shop|/w/Shop/Foo.Bar/Orders", "Foo.Bar.Orders"),
            ("/w/Shop|/w/Shop/My_Dir", "My_Dir"),
            ("/w/Shop|/w/Shop/Sub-x.y z/1st/Ok", string.Empty),
            ("/w/Shop|/w/Shop/Foo.Bar/2nd", string.Empty),
            ("/w/Shop|/w/Shop/A.9b", string.Empty),
            ("/w/Shop|/w/Shop/a..b", string.Empty),
            ("/w/Shop|/w/Shopping/Billing", string.Empty),
            ("/w/Shop|/elsewhere", string.Empty),
            (@"C:\w\Shop|C:\w\Shop\Foo.Bar\Orders", "Foo.Bar.Orders"),
            (@"C:\w\Shop|C:\w\Shop\Sub-x\1st", string.Empty),
        ];
        TheoryData<string, string, string> rows = [];
        foreach (string template in TemplateTree.Names)
        {
            foreach ((string pair, string expected) in cases)
            {
                rows.Add(template, pair, expected);
            }
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(Templates))]
    public void TheRelativeFolderStepsAreTheFourPinnedOnesInOrder(string template)
    {
        Assert.Equal("regex", TemplateTree.ConfigValue(template, "symbols", "relativeFolder", "generator"));
        Assert.Equal("directoryPair", TemplateTree.ConfigValue(template, "symbols", "relativeFolder", "parameters", "source"));
        Assert.Equal(_steps, StepsOf(template));
    }

    [Theory]
    [MemberData(nameof(Folders))]
    public void TheStepsTurnTheDirectoryPairIntoAnIdentifierFolderOrNone(string template, string directoryPair, string expected)
    {
        string folder = directoryPair;
        foreach ((string regex, string replacement) in StepsOf(template))
        {
            folder = Regex.Replace(folder, regex, replacement, RegexOptions.None, _timeout);
        }

        Assert.Equal(expected, folder);
    }

    private static (string Regex, string Replacement)[] StepsOf(string template)
    {
        JsonElement steps = TemplateTree.RequiredConfigElement(template, "symbols", "relativeFolder", "parameters", "steps");
        return [.. steps.EnumerateArray().Select(step => (step.GetProperty("regex").GetString() ?? string.Empty, step.GetProperty("replacement").GetString() ?? string.Empty))];
    }
}
