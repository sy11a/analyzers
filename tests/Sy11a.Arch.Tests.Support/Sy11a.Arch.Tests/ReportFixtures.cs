using System.Globalization;

namespace Sy11a.Arch.Tests;

/// <summary>
/// On-disk solutions for the report data of <c>sy11a-arch</c>: one project that holds a manifest's namespaces (<c>diagram</c>),
/// and two projects with a scripted git history (change coupling). Nothing but the SDK, so that restore works offline.
/// </summary>
public static class ReportFixtures
{
    public const string Clean = "version: 1\nrules: []\n";

    public const string CouplingTop = "| App/A.cs | App/B.cs | 100% | 6 | 6 | 6 |";

    private const string Ignored = "bin/\nobj/\nartifacts/\n";

    private const string Slnx = "<Solution>\n  <Project Path=\"App/App.csproj\" />\n  <Project Path=\"Lib/Lib.csproj\" />\n</Solution>\n";

    /// <summary>
    /// One project <c>App</c> with <paramref name="source"/> and <paramref name="manifest"/>; returns the solution path.
    /// </summary>
    internal static string SingleProject(TempDirectory directory, string manifest, string source)
    {
        _ = directory.WriteFile("App/App.csproj", CheckFixtures.Csproj(string.Empty));
        _ = directory.WriteFile("App/Code.cs", source);
        _ = directory.WriteFile("architecture.yaml", manifest);
        return directory.WriteFile("Fixture.slnx", "<Solution>\n  <Project Path=\"App/App.csproj\" />\n</Solution>\n");
    }

    /// <summary>
    /// Two projects (<c>App</c> with <c>A.cs</c> and <c>B.cs</c>, <c>Lib</c> with <c>L.cs</c>); with <paramref name="git"/>, a repository whose
    /// first commit adds everything and whose next five commits change <c>A.cs</c> and <c>B.cs</c> together (revs 6, 6, shared 6, 100%).
    /// </summary>
    internal static async Task<string> CouplingRepositoryAsync(TempDirectory directory, string manifest, bool git, CancellationToken cancellationToken)
    {
        _ = directory.WriteFile(".gitignore", Ignored);
        _ = directory.WriteFile("architecture.yaml", manifest);
        _ = directory.WriteFile("App/App.csproj", CheckFixtures.Csproj(string.Empty));
        _ = directory.WriteFile("App/A.cs", "namespace App\n{\n    public class A\n    {\n    }\n}\n");
        _ = directory.WriteFile("App/B.cs", "namespace App\n{\n    public class B\n    {\n    }\n}\n");
        _ = directory.WriteFile("Lib/Lib.csproj", CheckFixtures.Csproj(string.Empty));
        _ = directory.WriteFile("Lib/L.cs", "namespace Lib\n{\n    public class L\n    {\n    }\n}\n");
        string solution = directory.WriteFile("Fixture.slnx", Slnx);
        if (!git)
        {
            return solution;
        }

        await GitAsync(directory, cancellationToken, "init", "-q");
        await CommitAllAsync(directory, "initial", cancellationToken);
        for (int i = 1; i <= 5; i++)
        {
            string line = "// change " + i.ToString(CultureInfo.InvariantCulture) + "\n";
            await File.AppendAllTextAsync(directory.Combine("App", "A.cs"), line, cancellationToken);
            await File.AppendAllTextAsync(directory.Combine("App", "B.cs"), line, cancellationToken);
            await CommitAllAsync(directory, "change " + i.ToString(CultureInfo.InvariantCulture), cancellationToken);
        }

        return solution;
    }

    /// <summary>
    /// The files and directories under <paramref name="directory"/>, except what the build and restore write (<c>bin</c>, <c>obj</c>).
    /// </summary>
    internal static IReadOnlyList<string> Listing(TempDirectory directory)
    {
        return [.. Directory.EnumerateFileSystemEntries(directory.Path, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(directory.Path, path).Replace('\\', '/'))
            .Where(path => !path.Split('/').Any(segment => segment is "obj" or "bin"))
            .Order(StringComparer.Ordinal),
        ];
    }

    internal static async Task CommitAllAsync(TempDirectory directory, string message, CancellationToken cancellationToken)
    {
        await GitAsync(directory, cancellationToken, "add", "-A");
        await GitAsync(directory, cancellationToken, "-c", "user.name=fixture", "-c", "user.email=fixture@example.com", "-c", "commit.gpgsign=false", "commit", "-q", "-m", message);
    }

    internal static async Task GitAsync(TempDirectory directory, CancellationToken cancellationToken, params string[] arguments)
    {
        CommandRun run = await CommandRunner.RunAsync("git", arguments, directory.Path, new Dictionary<string, string>(StringComparer.Ordinal), cancellationToken);
        Assert.True(run.ExitCode is 0, "git " + string.Join(' ', arguments) + Environment.NewLine + run.Describe());
    }
}
