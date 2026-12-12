using System.Diagnostics;
using System.Globalization;
using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.Tests;

/// <summary>
/// Evaluates a generated <c>sy11a.inject.props</c> with a real MSBuild: a tiny project imports it, sets the language and the
/// compiler API version a C# build has at CoreCompile, runs the selection target and prints what it picked.
/// </summary>
internal static class MsBuildProbe
{
    private const string ItemPrefix = "ITEM=";

    private const string PropertyPrefix = "PROP ";

    /// <summary>
    /// The result of one probe run.
    /// </summary>
    internal sealed record Outcome(IReadOnlyList<string> SelectedPaths, IReadOnlyDictionary<string, string> Properties);

    public static async Task<Outcome> EvaluateAsync(string propsPath, string compilerApiVersion, params string[] propertyNames)
    {
        string directory = Directory.CreateTempSubdirectory("sy11a-inject-probe-").FullName;
        try
        {
            string project = Path.Combine(directory, "probe.proj");
            await File.WriteAllTextAsync(project, ProbeProject(propsPath, compilerApiVersion, propertyNames), TestContext.Current.CancellationToken);
            string output = await RunAsync(directory, project);
            return Parse(output);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string ProbeProject(string propsPath, string compilerApiVersion, string[] propertyNames)
    {
        string properties = string.Concat(propertyNames.Select(name => $"    <Message Importance=\"high\" Text=\"{PropertyPrefix}{name}=$({name})\" />\n"));
        return $"""
            <Project>
              <PropertyGroup>
                <Language>C#</Language>
                <CompilerApiVersion>{compilerApiVersion}</CompilerApiVersion>
              </PropertyGroup>
              <Import Project="{InjectFileWriter.EscapeForXml(propsPath)}" />
              <Target Name="Probe" DependsOnTargets="_Sy11aInjectSelectAnalyzers">
            {properties}    <Message Importance="high" Text="{ItemPrefix}%(Sy11aInjectSelectedAnalyzers.FullPath)" />
              </Target>
            </Project>
            """;
    }

    private static Outcome Parse(string output)
    {
        List<string> items = [];
        Dictionary<string, string> properties = [with(StringComparer.Ordinal)];
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.TrimEnd('\r').TrimStart();
            if (line.StartsWith(PropertyPrefix, StringComparison.Ordinal))
            {
                string pair = line[PropertyPrefix.Length..];
                int equals = pair.IndexOf('=', StringComparison.Ordinal);
                properties[pair[..equals]] = pair[(equals + 1)..];
            }
            else if (line.Length > ItemPrefix.Length && line.StartsWith(ItemPrefix, StringComparison.Ordinal))
            {
                items.Add(line[ItemPrefix.Length..]);
            }
        }

        return new Outcome(items, properties);
    }

    private static async Task<string> RunAsync(string workingDirectory, string project)
    {
        ProcessStartInfo startInfo = ChildProcess.DotnetStartInfo(
            workingDirectory,
            ["msbuild", project, "-target:Probe", "-nologo", "-verbosity:minimal", "-nodeReuse:false"]);
        ChildProcess.SetDotnetEnvironment(startInfo, environment: null);

        (int exitCode, string output, string errors) = await ChildProcess.RunToEndAsync(
            startInfo,
            "dotnet msbuild " + project,
            TierTimeout.CommandBound,
            TestContext.Current.CancellationToken);
        Assert.True(
            exitCode is 0,
            string.Create(CultureInfo.InvariantCulture, $"dotnet msbuild failed ({exitCode}):") + Environment.NewLine + output + Environment.NewLine + errors);
        return output;
    }
}
