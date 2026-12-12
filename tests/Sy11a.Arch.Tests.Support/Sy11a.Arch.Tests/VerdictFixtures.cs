namespace Sy11a.Arch.Tests;

/// <summary>
/// The workspace fixtures of the verdict tests (<c>check --changed --workspace</c> with a committed base), shared by the profile and the pack buckets.
/// </summary>
public static class VerdictFixtures
{
    internal const string Targets = "namespace Shop.DataAccess { public class Repo { } }\n";

    internal const string DebtManifest =
        "version: 1\n"
        + "layers:\n"
        + "  Web:\n"
        + "    namespaces: [\"Shop.Web\"]\n"
        + "  DataAccess:\n"
        + "    namespaces: [\"Shop.DataAccess\"]\n"
        + "rules:\n"
        + "  - from: Web\n"
        + "    to: [\"@dotnet-core\"]\n"
        + "    principle: p\n"
        + "  - from: Web\n"
        + "    to: [DataAccess]\n"
        + "    principle: p\n"
        + "    debt: true\n"
        + "    reason: \"legacy\"\n";

    internal static string Sya0005Class(string member) => "namespace Shop.Web\n{\n    public class B\n    {\n        " + member + "\n    }\n}\n";

    // Base: Targets plus an empty class B (a debt-only use added in the head is SYA0005); returns the fixture with the committed base.
    internal static async Task<ProfileWorkspaceFixture> DebtBaseAsync(string project, string baseClass)
    {
        ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(project, Targets, TestContext.Current.CancellationToken);
        fixture.WriteManifest(DebtManifest);
        fixture.WriteRepositoryFile("App/Web/B.cs", baseClass);
        await fixture.CommitBaseAsync(TestContext.Current.CancellationToken);
        return fixture;
    }

    internal static string DebtProject()
    {
        return ProfileWorkspaceFixture.ProjectDroppingCodeInRelease().Replace(
            "  <ItemGroup Condition=\"'$(Configuration)' == 'Release'\">\n    <Compile Remove=\"Code.cs\" />\n  </ItemGroup>\n",
            string.Empty,
            StringComparison.Ordinal);
    }

    internal static string Yaml(params (string Rule, string Symbol, string BodyHash, string Reason, string Approved)[] entries)
    {
        List<string> lines = ["verdicts:"];
        foreach ((string rule, string symbol, string bodyHash, string reason, string approved) in entries)
        {
            lines.Add($"  - rule: {rule}");
            lines.Add($"    symbol: \"{symbol}\"");
            lines.Add($"    bodyHash: \"{bodyHash}\"");
            lines.Add($"    reason: \"{reason}\"");
            lines.Add($"    approved: {approved}");
        }

        return string.Join('\n', lines) + "\n";
    }

    internal static string LatestReportPath(string workspace)
        => Directory.GetFiles(Path.Combine(workspace, "reports"), "*-arch.json").Order(StringComparer.Ordinal).Last();
}
