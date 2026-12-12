namespace Sy11a.Arch.Tests;

/// <summary>
/// The unmarked list of <c>sy11a-arch pack --diff</c> (0005 step 4, R-031): the public types of a touched file that sit in a layer with <c>shapes:</c>
/// and carry no marker, in the Advisory section. A real child process on a one-project git repository, as <see cref="ArchPackDiffTests"/>.
/// </summary>
public sealed class ArchPackDiffShapesTests
{
    private const string ShapedManifest = """
        version: 1
        layers:
          Domain:
            namespaces: ["App"]
            shapes: [aggregate, value-object]
          Zeta:
            namespaces: ["App.Both"]
            shapes: [aggregate]
          Alpha:
            namespaces: ["App.Both"]
            shapes: [value-object]
          Plain:
            namespaces: ["App.Plain"]
        rules: []

        """;

    private const string UnshapedManifest = """
        version: 1
        layers:
          Domain:
            namespaces: ["App"]
        rules: []

        """;

    private const string Markers = """
        namespace App
        {
            public interface IAggregateRoot
            {
            }

            public interface IValueObject
            {
            }
        }

        """;

    private const string Untouched = """
        namespace App
        {
            public class Untouched
            {
            }
        }

        """;

    private const string Touched = """
        namespace App
        {
            public class Order : IAggregateRoot
            {
            }

            public class Loose
            {
            }

            public record Money(decimal Amount);

            public struct Point
            {
            }

            public class Tagged : IValueObject
            {
            }

            internal class Hidden
            {
            }

            public interface IThing
            {
            }

            public enum Kind
            {
                None,
            }

            public static class Helpers
            {
            }
        }

        namespace App.Both
        {
            public class Shared
            {
            }
        }

        namespace App.Plain
        {
            public class Quiet
            {
            }
        }

        """;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<string[]> AdvisoryAsync(string manifest)
    {
        using TempDirectory directory = new();
        string solution = await DuplicatesRepository.BaseAsync(
            directory,
            ("architecture.yaml", manifest),
            ("App/Markers.cs", Markers),
            ("App/Untouched.cs", Untouched));
        await DuplicatesRepository.ChangeAsync(directory, ("App/Touched.cs", Touched));

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "--diff", "--base", "main", "--target", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        string[] lines = run.Output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        return [.. lines.SkipWhile(static line => line is not "## Advisory").Skip(1).TakeWhile(static line => !line.StartsWith("## ", StringComparison.Ordinal))];
    }

    [Fact]
    public async Task APublicUnmarkedTypeInATouchedFileOfAShapedLayer_IsListedWithItsLayersSortedAndJoinedAsync()
    {
        string[] advisory = await AdvisoryAsync(ShapedManifest);

        Assert.Equal(
            [
                "- unmarked in shaped layer Alpha, Zeta: Shared",
                "- unmarked in shaped layer Domain: Loose",
                "- unmarked in shaped layer Domain: Money",
                "- unmarked in shaped layer Domain: Point",
            ],
            advisory,
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task WithoutShapes_TheAdvisorySectionHasNoUnmarkedListAsync()
    {
        string[] advisory = await AdvisoryAsync(UnshapedManifest);

        Assert.Equal(["- no advisory findings"], advisory, StringComparer.Ordinal);
    }
}
