using System.Globalization;
using System.Text;

namespace Sy11a.Arch.Tests;

/// <summary>
/// A <see cref="ProfileWorkspaceFixture"/> repository whose <c>Code.cs</c> has a rule debt edge (<c>Core</c> to <c>Legacy</c>), a use no rule allows
/// (<c>Core</c> to <c>Web</c>), a method of cyclomatic complexity 41 recorded in <c>metric_debt</c>, and a type that crosses the watch line of the
/// maintainability index, the class coupling and the depth of inheritance. The branch <c>base</c> holds a first commit and <c>HEAD</c> is one commit
/// ahead of it, so <c>pack --diff --base base</c> has a change set.
/// </summary>
public sealed class WorkspaceScenario : IDisposable
{
    public const string Manifest =
        "version: 1\n"
        + "layers:\n"
        + "  Core:\n"
        + "    namespaces: [\"Shop.Core\"]\n"
        + "  Legacy:\n"
        + "    namespaces: [\"Shop.Legacy\"]\n"
        + "  Web:\n"
        + "    namespaces: [\"Shop.Web\"]\n"
        + "rules:\n"
        + "  - from: Core\n"
        + "    to: [\"@dotnet-core\"]\n"
        + "    principle: p\n"
        + "  - from: Core\n"
        + "    to: [Legacy]\n"
        + "    principle: migration\n"
        + "    debt: true\n"
        + "    reason: \"old billing\"\n"
        + "metric_debt:\n"
        + "  - project: \"App\"\n"
        + "    symbol: \"M:Shop.Core.Hub.Use(System.Boolean)\"\n"
        + "    cyclomatic_complexity: 40\n";

    /// <summary>
    /// What a repository root holding another manifest than the workspace's looks like: a manifest that does not parse, so that any read of it is an error.
    /// </summary>
    public const string UnreadableManifest = "version: 1\nrules: [\n";

    public const string OtherPolicyProps = "<Project>\n  <PropertyGroup>\n    <Sy11aAnalyzersVersion>0.0.1-other</Sy11aAnalyzersVersion>\n  </PropertyGroup>\n</Project>\n";

    private const int Dependencies = 70;

    private const int Branches = 40;

    private const int Statements = 200;

    private WorkspaceScenario(ProfileWorkspaceFixture fixture) => Fixture = fixture;

    public ProfileWorkspaceFixture Fixture { get; }

    public string Repository => Fixture.Repository;

    public string Workspace => Fixture.Workspace;

    public string CodePath => Path.Combine(Fixture.Repository, "App", "Code.cs");

    public string Solution => Path.Combine(Fixture.Repository, "Fixture.slnx");

    /// <summary>
    /// Creates the repository. <paramref name="repositoryManifest"/> is committed as the repository root's <c>architecture.yaml</c>;
    /// <paramref name="workspaceManifest"/>, when not null, is written into the workspace.
    /// </summary>
    public static async Task<WorkspaceScenario> CreateAsync(string repositoryManifest, string? workspaceManifest, CancellationToken cancellationToken)
    {
        ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(ProfileWorkspaceFixture.DefaultProject, "namespace Shop.Core { public class Seed { } }\n", cancellationToken);
        WorkspaceScenario scenario = new(fixture);
        fixture.WriteRepositoryFile("App/Deps.cs", Deps());
        fixture.WriteRepositoryFile("architecture.yaml", repositoryManifest);
        if (workspaceManifest is not null)
        {
            fixture.WriteManifest(workspaceManifest);
        }

        await fixture.CommitBaseAsync(cancellationToken);
        fixture.WriteRepositoryFile("App/Code.cs", Code());
        await fixture.GitAsync(cancellationToken, "add", "-A");
        await fixture.GitAsync(cancellationToken, "-c", "user.name=fixture", "-c", "user.email=fixture@example.com", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "change");
        return scenario;
    }

    public void Dispose() => Fixture.Dispose();

    private static string Deps()
    {
        StringBuilder text = new("namespace Shop.Core\n{\n");
        for (int i = 0; i < Dependencies; i++)
        {
            _ = text.Append(CultureInfo.InvariantCulture, $"    public class Dep{i:D2}\n    {{\n        public int Value{i:D2};\n    }}\n");
        }

        _ = text.Append("}\n");
        return text.ToString();
    }

    private static string Code()
    {
        StringBuilder text = new();
        _ = text.Append("namespace Shop.Legacy { public class Old { } }\n");
        _ = text.Append("namespace Shop.Web { public class Page { } }\n");
        _ = text.Append("namespace Shop.Core\n{\n");
        _ = text.Append("    public class Level1 { }\n    public class Level2 : Level1 { }\n    public class Level3 : Level2 { }\n");
        _ = text.Append("    public class Hub : Level3\n    {\n");
        _ = text.Append("        public Shop.Legacy.Old Old = null!;\n        public Shop.Web.Page Page = null!;\n");
        _ = text.Append("        public int Use(bool x)\n        {\n            int total = 0;\n");
        for (int i = 0; i < Dependencies; i++)
        {
            _ = text.Append(CultureInfo.InvariantCulture, $"            Dep{i:D2} d{i:D2} = new Dep{i:D2}();\n            total += d{i:D2}.Value{i:D2};\n");
        }

        for (int i = 0; i < Branches; i++)
        {
            _ = text.Append(CultureInfo.InvariantCulture, $"            if (x) {{ total += {i} * 3 + 7; }}\n");
        }

        for (int i = 0; i < Statements; i++)
        {
            _ = text.Append(CultureInfo.InvariantCulture, $"            total = total * {i + 2} + {i} - total / {i + 5};\n");
        }

        _ = text.Append("            return total;\n        }\n    }\n}\n");
        return text.ToString();
    }
}
