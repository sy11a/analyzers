using System.Text.RegularExpressions;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The one-project git repository the duplicate tests and the pack diff tests build: a base committed on <c>main</c>, a change on a branch,
/// and the method text the clones are made of. Shared by the duplicates and the pack buckets.
/// </summary>
public static class DuplicatesRepository
{
    internal const string Manifest =
        "version: 1\n"
        + "layers:\n"
        + "  App:\n"
        + "    namespaces: [\"App\"]\n"
        + "rules:\n"
        + "  - from: App\n"
        + "    to: [\"@dotnet-core\"]\n"
        + "    principle: p\n";

    internal const string Project = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n    <Nullable>enable</Nullable>\n    <ImplicitUsings>disable</ImplicitUsings>\n  </PropertyGroup>\n</Project>\n";

    private const string Solution = "<Solution>\n  <Project Path=\"App/App.csproj\" />\n</Solution>\n";

    internal const string Usings = "using System.Collections.Generic;\n\nnamespace App\n{\n";

    internal static string OriginalMethod { get; } = Method("Total", "lines", "taxRate", "express", "subtotal", "count", "discount", "taxed", "line", "i");

    internal static string Method(string name, string list, string rate, string flag, string sum, string count, string rebate, string gross, string item, string index)
    {
        return $$"""
                public decimal {{name}}(IReadOnlyList<decimal> {{list}}, decimal {{rate}}, bool {{flag}})
                {
                    decimal {{sum}} = 0m;
                    int {{count}} = 0;
                    foreach (decimal {{item}} in {{list}})
                    {
                        if ({{item}} <= 0m)
                        {
                            continue;
                        }

                        {{sum}} += {{item}};
                        {{count}}++;
                    }

                    decimal {{rebate}} = {{count}} > 10 ? {{sum}} * 0.1m : {{count}} > 5 ? {{sum}} * 0.05m : 0m;
                    decimal {{gross}} = ({{sum}} - {{rebate}}) * (1m + {{rate}});
                    if ({{flag}})
                    {
                        {{gross}} += 15m + {{count}} * 0.5m;
                    }

                    for (int {{index}} = 0; {{index}} < {{count}}; {{index}}++)
                    {
                        {{gross}} -= {{index}} % 2 == 0 ? 0.01m : 0m;
                    }

                    return decimal.Round({{gross}}, 2);
                }
        """;
    }

    internal static string Orders(string extraMembers = "")
        => Usings + "    public class OrderCalculator\n    {\n" + OriginalMethod + "\n" + extraMembers + "    }\n}\n";

    internal static async Task<CommandRun> GitAsync(string directory, params string[] arguments)
    {
        CommandRun run = await CommandRunner.RunAsync("git", arguments, directory, new Dictionary<string, string>(StringComparer.Ordinal), TestContext.Current.CancellationToken);
        Assert.True(run.ExitCode is 0, "git " + string.Join(' ', arguments) + Environment.NewLine + run.Describe());
        return run;
    }

    internal static async Task CommitAsync(string directory, string message)
    {
        _ = await GitAsync(directory, "add", "-A");
        _ = await GitAsync(directory, "-c", "user.name=fixture", "-c", "user.email=fixture@example.com", "-c", "commit.gpgsign=false", "commit", "-q", "-m", message);
    }

    /// <summary>
    /// Writes the project and <paramref name="files"/>, commits them on <c>main</c> and returns the solution path.
    /// </summary>
    internal static async Task<string> BaseAsync(TempDirectory directory, params (string Name, string Content)[] files)
    {
        _ = directory.WriteFile(".gitignore", "bin/\nobj/\nartifacts/\n");
        _ = directory.WriteFile("architecture.yaml", Manifest);
        _ = directory.WriteFile("App/App.csproj", Project);
        foreach ((string name, string content) in files)
        {
            _ = directory.WriteFile(name, content);
        }

        string solution = directory.WriteFile("Fixture.slnx", Solution);
        _ = await GitAsync(directory.Path, "init", "-q", "-b", "main");
        await CommitAsync(directory.Path, "base");
        return solution;
    }

    /// <summary>
    /// Writes <paramref name="files"/> on a branch cut from <c>main</c> and commits them.
    /// </summary>
    internal static async Task ChangeAsync(TempDirectory directory, params (string Name, string Content)[] files)
    {
        _ = await GitAsync(directory.Path, "checkout", "-q", "-b", "change");
        foreach ((string name, string content) in files)
        {
            _ = directory.WriteFile(name, content);
        }

        await CommitAsync(directory.Path, "change");
    }

    /// <summary>
    /// Asserts how git sees the change against <c>main</c>: a rename (R&lt;score&gt;) per move when <paramref name="paired"/>, else a deletion
    /// plus an addition per move.
    /// </summary>
    internal static async Task AssertGitPairingAsync(string directory, (string From, string To)[] moves, bool paired)
    {
        string status = (await GitAsync(directory, "diff", "-M", "--name-status", "main")).Output;
        foreach ((string from, string to) in moves)
        {
            string[] expected = paired
                ? [$@"(?m)^R\d+\t{Regex.Escape(from)}\t{Regex.Escape(to)}$"]
                : [$"(?m)^A\t{Regex.Escape(to)}$", $"(?m)^D\t{Regex.Escape(from)}$"];
            foreach (string pattern in expected)
            {
                Assert.Matches(pattern, status);
            }
        }
    }
}
