using Xunit;

namespace Sy11a.Analyzers.Tests;

/// <summary>
/// 0006 R-043: the package project's <c>_Sy11aCheckRuleKinds</c> target fails with SY-NOKIND when a policy globalconfig
/// sets a rule to error by its own line and <c>policy/rule-kinds.json</c> has no kind for it. The target runs alone with
/// <c>dotnet msbuild -t</c> on a copy of the package project and the root build files, so no restore, build or pack of
/// the real tree is needed and the real policy files are never edited.
/// </summary>
public sealed class RuleKindsTargetTests(PackageFixture package) : IDisposable
{
    private const string Target = "_Sy11aCheckRuleKinds";
    private const string PackageProject = "src/Sy11a.Analyzers/Sy11a.Analyzers.csproj";

    private static readonly string[] _rootFiles = ["global.json", "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"];

    private static readonly string[] _packageFolders = ["build", "buildTransitive", "policy"];

    // The target run alone on the copy: `dotnet msbuild <package project> -t:<target>`, with no variables over the child environment.
    private static readonly string[] _targetRun = ["msbuild", PackageProject, "-t:" + Target, "-nologo"];

    private static readonly Dictionary<string, string> _noEnvironment = [with(StringComparer.Ordinal)];

    private readonly string _copy = Directory.CreateTempSubdirectory("sy11a-nokind-").FullName;

    public void Dispose() => Directory.Delete(_copy, recursive: true);

    [Fact]
    public async Task UnchangedPolicy_PassesTheCheckAsync()
    {
        CopyPackageProject();

        CommandResult result = await PackageFixture.RunDotnetAsync(_copy, _targetRun, _noEnvironment, TestContext.Current.CancellationToken);

        Assert.True(result.ExitCode is 0, result.Describe());
        Assert.DoesNotContain("SY-NOKIND", result.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Sy11a.Analyzers.globalconfig")]
    [InlineData("Sy11a.Analyzers.TestProjects.globalconfig")]
    public async Task AnErrorRuleWithoutAKind_FailsWithSyNoKindNamingItAsync(string globalConfig)
    {
        CopyPackageProject();
        await File.AppendAllTextAsync(PolicyFile("buildTransitive", globalConfig), SeverityLine("ZZ9999", "error"), TestContext.Current.CancellationToken);

        CommandResult result = await PackageFixture.RunDotnetAsync(_copy, _targetRun, _noEnvironment, TestContext.Current.CancellationToken);

        AssertFailsWithOneNoKindErrorNaming(result, "ZZ9999");
    }

    [Fact]
    public async Task AWarningRuleWithoutAKind_PassesTheCheckAsync()
    {
        CopyPackageProject();
        await File.AppendAllTextAsync(PolicyFile("buildTransitive", "Sy11a.Analyzers.globalconfig"), SeverityLine("ZZ9999", "warning"), TestContext.Current.CancellationToken);

        CommandResult result = await PackageFixture.RunDotnetAsync(_copy, _targetRun, _noEnvironment, TestContext.Current.CancellationToken);

        Assert.True(result.ExitCode is 0, result.Describe());
        Assert.Empty(NoKindErrors(result));
    }

    // #501: unescaped, the '+' in AB+1 made the pattern match "ABB1", so the kindless AB+1 passed the check.
    [Fact]
    public async Task ARuleIdWithARegexMetacharacter_MatchesOnlyItselfInTheKindsFileAsync()
    {
        CopyPackageProject();
        string kinds = PolicyFile("policy", "rule-kinds.json");
        string text = await File.ReadAllTextAsync(kinds, TestContext.Current.CancellationToken);
        const string entry = "[\n  {\n    \"id\": \"ABB1\",\n    \"kind\": \"quality\",\n    \"effect\": \"block\",\n    \"variant\": null,\n    \"reason\": \"test\"\n  },";
        await File.WriteAllTextAsync(kinds, entry + text[(text.IndexOf('[', StringComparison.Ordinal) + 1)..], TestContext.Current.CancellationToken);
        await File.AppendAllTextAsync(PolicyFile("buildTransitive", "Sy11a.Analyzers.globalconfig"), SeverityLine("AB+1", "error"), TestContext.Current.CancellationToken);

        CommandResult result = await PackageFixture.RunDotnetAsync(_copy, _targetRun, _noEnvironment, TestContext.Current.CancellationToken);

        AssertFailsWithOneNoKindErrorNaming(result, "AB+1");
    }

    [Fact]
    public async Task AMissingKindsFile_FailsWithSyNoKindAsync()
    {
        CopyPackageProject();
        File.Delete(PolicyFile("policy", "rule-kinds.json"));

        CommandResult result = await PackageFixture.RunDotnetAsync(_copy, _targetRun, _noEnvironment, TestContext.Current.CancellationToken);

        AssertFailsWithOneNoKindErrorNaming(result, "rule-kinds.json is missing");
    }

    // The check failed with exactly one distinct SY-NOKIND error, and that error names `expected`.
    private static void AssertFailsWithOneNoKindErrorNaming(CommandResult result, string expected)
    {
        Assert.True(result.ExitCode is not 0, "the check unexpectedly passed:" + Environment.NewLine + result.Describe());
        string error = Assert.Single(NoKindErrors(result));
        Assert.Contains(expected, error, StringComparison.Ordinal);
    }

    // One line per error: MSBuild repeats each error in its closing summary, so the distinct lines are counted.
    private static string[] NoKindErrors(CommandResult result)
    {
        return
        [
            .. result.Output.Split('\n')
                .Select(line => line.Trim())
                .Where(line => line.Contains("error SY-NOKIND", StringComparison.Ordinal))
                .Distinct(StringComparer.Ordinal),
        ];
    }

    private string PolicyFile(string folder, string name) => Path.Combine(_copy, "src", "Sy11a.Analyzers", folder, name);

    // The line that sets the rule's severity, appended to the copy's buildTransitive globalconfig of that name.
    private static string SeverityLine(string ruleId, string severity) => $"\ndotnet_diagnostic.{ruleId}.severity = {severity}\n";

    private void CopyPackageProject()
    {
        foreach (string file in _rootFiles)
        {
            File.Copy(Path.Combine(package.RepositoryRoot, file), Path.Combine(_copy, file));
        }

        string source = Path.Combine(package.RepositoryRoot, "src", "Sy11a.Analyzers");
        string target = Path.Combine(_copy, "src", "Sy11a.Analyzers");
        foreach (string folder in _packageFolders.Prepend(string.Empty))
        {
            string to = Path.Combine(target, folder);
            _ = Directory.CreateDirectory(to);
            foreach (string file in Directory.GetFiles(Path.Combine(source, folder)))
            {
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
            }
        }
    }
}
