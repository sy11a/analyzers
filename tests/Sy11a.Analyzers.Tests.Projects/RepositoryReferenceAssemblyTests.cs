using System.Text.Json;
using Xunit;

namespace Sy11a.Analyzers.Tests;

/// <summary>
/// The projects of this repository as Roslyn's MSBuildWorkspace loads them (sy11a-arch, #1344): a project reference
/// resolves to a metadata reference through the referenced project's <c>OutputRefFilePath</c>, so a netstandard2.0
/// project, which produces no reference assembly by default, loads as a project reference without a matching
/// metadata reference (SY-LOAD-WARN).
/// </summary>
public sealed class RepositoryReferenceAssemblyTests(PackageFixture package)
{
    private const string NetStandard = "netstandard2.0";

    private sealed record Evaluated(string TargetFramework, string TargetFrameworks, string ProduceReferenceAssembly);

    private async Task<Evaluated> EvaluateAsync(string project, params string[] extra)
    {
        CommandResult result = await PackageFixture.RunDotnetAsync(
            package.RepositoryRoot,
            ["msbuild", project, "-getProperty:TargetFramework,TargetFrameworks,ProduceReferenceAssembly", .. extra],
            new Dictionary<string, string>(StringComparer.Ordinal),
            TestContext.Current.CancellationToken);
        Assert.True(result.ExitCode is 0, result.Describe());
        JsonElement properties = JsonElement.Parse(result.Output).GetProperty("Properties");
        return new Evaluated(
            properties.GetProperty("TargetFramework").GetString()!,
            properties.GetProperty("TargetFrameworks").GetString()!,
            properties.GetProperty("ProduceReferenceAssembly").GetString()!);
    }

    // The value the netstandard2.0 build of the project evaluates, or null when the project does not target it. A
    // multi-targeting project is evaluated again as its netstandard2.0 inner build.
    private async Task<string?> NetStandardProduceReferenceAssemblyAsync(string project)
    {
        Evaluated evaluated = await EvaluateAsync(project);
        if (string.Equals(evaluated.TargetFramework, NetStandard, StringComparison.OrdinalIgnoreCase))
        {
            return evaluated.ProduceReferenceAssembly;
        }

        bool multiTargetsNetStandard = evaluated.TargetFrameworks
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Contains(NetStandard, StringComparer.OrdinalIgnoreCase);
        return multiTargetsNetStandard ? (await EvaluateAsync(project, "-p:TargetFramework=" + NetStandard)).ProduceReferenceAssembly : null;
    }

    [Fact]
    public async Task EveryNetStandard20ProjectUnderSrc_ProducesAReferenceAssemblyAsync()
    {
        string source = Path.Combine(package.RepositoryRoot, "src");
        string[] projects =
        [
            .. Directory.EnumerateFiles(source, "*.csproj", SearchOption.AllDirectories)
                .Where(p => !Path.GetRelativePath(source, p).Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"))
                .Order(StringComparer.Ordinal),
        ];

        List<string> netStandard = [];
        List<string> offending = [];
        foreach (string project in projects)
        {
            string? value = await NetStandardProduceReferenceAssemblyAsync(project);
            if (value is null)
            {
                continue;
            }

            string relative = Path.GetRelativePath(package.RepositoryRoot, project);
            netStandard.Add(relative);
            if (!string.Equals(value, "true", StringComparison.OrdinalIgnoreCase))
            {
                offending.Add($"{relative} (ProduceReferenceAssembly='{value}')");
            }
        }

        Assert.NotEmpty(netStandard);
        Assert.True(
            offending.Count is 0,
            $"{offending.Count} of {netStandard.Count} netstandard2.0 projects under src/ produce no reference assembly, so MSBuildWorkspace finds no metadata reference for a project reference to them:{Environment.NewLine}  "
            + string.Join(Environment.NewLine + "  ", offending));
    }
}
