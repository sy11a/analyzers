using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Sy11a.Catalog.Analysis;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Catalog.Cli;

internal static partial class AuditBuildRunner
{
    public static async Task<(int exit, string stdout, string stderr)> RunBuildAsync(
        CorpusRepositoryEntry entry,
        string copyRoot,
        string targetsPath,
        string runDir,
        bool usePolicy,
        CancellationToken cancellationToken)
    {
        List<string> targets = ResolveTargets(entry, copyRoot);
        if (targets.Count is 0)
        {
            return (2, string.Empty, "No solution or projects specified.");
        }

        StringBuilder stdout = new();
        StringBuilder stderr = new();
        int overallExit = 0;

        foreach (string target in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProcessStartInfo? startInfo = BuildTargetStartInfo(
                copyRoot, target, targetsPath, runDir, usePolicy, out string? resolveError);
            int exit;
            string? so;
            string? se;
            if (startInfo is null)
            {
                // The dotnet host could not be resolved: the step's could-not-start
                // answer, the same refusal as the no-targets one — exit 2 with the
                // reason on stderr.
                exit = 2;
                so = string.Empty;
                se = resolveError;
            }
            else
            {
                (exit, so, se) = await CatalogDotnetStart.RunAsync(startInfo, cancellationToken).ConfigureAwait(false);
            }

            _ = stdout.Append(so);
            _ = stderr.Append(se);
            if (exit is not 0)
            {
                overallExit = exit;
            }
        }

        return (overallExit, stdout.ToString(), stderr.ToString());
    }

    private static List<string> ResolveTargets(CorpusRepositoryEntry entry, string copyRoot)
    {
        List<string> targets = [];
        if (!string.IsNullOrEmpty(entry.Solution))
        {
            targets.Add(Path.Combine(copyRoot, entry.Solution.Replace('/', Path.DirectorySeparatorChar)));
        }
        else if (entry.Projects is { Count: > 0 })
        {
            foreach (string project in entry.Projects)
            {
                targets.Add(Path.Combine(copyRoot, project.Replace('/', Path.DirectorySeparatorChar)));
            }
        }
        return targets;
    }

    // The start info of one target's build: the dotnet host and the arguments the
    // build runs. Null when the host could not be resolved; the reason is then in
    // `resolveError`.
    private static ProcessStartInfo? BuildTargetStartInfo(
        string copyRoot,
        string target,
        string targetsPath,
        string runDir,
        bool usePolicy,
        out string? resolveError)
    {
        // dotnet is started by full path (#951): the dotnet that runs this
        // tool (DotnetHost.Resolve, the runtime root — global.json still
        // decides the SDK), never a `dotnet` a PATH entry of the audited
        // copy supplies. DotnetHost's own InvalidOperationException (an
        // unresolvable dotnet root) is mapped to the step's could-not-start
        // answer by the caller — exit 2 with the reason on stderr, like the
        // no-targets refusal — so one broken host fails this repository's
        // build, never the whole audit loop.
        string dotnetPath;
        try
        {
            dotnetPath = DotnetHost.Resolve();
        }
        catch (InvalidOperationException ex)
        {
            resolveError = ex.Message;
            return null;
        }

        resolveError = null;
        return BuildDotnetBuildStartInfo(dotnetPath, copyRoot, target, targetsPath, runDir, usePolicy);
    }

    internal static ProcessStartInfo BuildDotnetBuildStartInfo(string dotnetPath, string copyRoot, string target, string targetsPath, string runDir, bool usePolicy)
    {
        List<string> arguments =
        [
            "build",
            target,
            "--no-incremental",
            "-nologo",
            $"-p:CustomAfterMicrosoftCommonTargets={targetsPath}",
            $"-p:Sy11aAuditRunDir={runDir}",
        ];
        if (usePolicy)
        {
            arguments.Add("-p:AnalysisLevel=11.0-all");
        }
        else
        {
            arguments.Add("-p:AnalysisLevel=11.0");
            arguments.Add("-p:AnalysisMode=All");
        }
        arguments.Add("-p:EnforceCodeStyleInBuild=true");
        arguments.Add("-p:RunAnalyzers=true");
        arguments.Add("-p:RunAnalyzersDuringBuild=true");
        arguments.Add("-p:GenerateDocumentationFile=true");
        arguments.Add("-p:TreatWarningsAsErrors=false");
        arguments.Add("-p:CodeAnalysisTreatWarningsAsErrors=false");
        arguments.Add("-p:WarningsAsErrors=");
        arguments.Add("-p:NoWarn=");

        // dotnet arrives resolved (BuildTargetStartInfo holds the DotnetHost
        // mapping). The build runs outside any sandbox, so it starts with
        // the catalog's closed allowlist (#1219): no inherited MSBuild
        // override or loader word, and a PATH of the trusted dotnet folder
        // and the system folders for the tools it calls by name.
        ProcessStartInfo startInfo = new(dotnetPath)
        {
            WorkingDirectory = copyRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in arguments)
        {
            startInfo.ArgumentList.Add(arg);
        }
        CatalogDotnetEnvironment.Apply(startInfo, dotnetPath);
        return startInfo;
    }

    public static List<CompiledProject> ReadManifest(string runDir)
    {
        List<CompiledProject> compiledProjects = [];
        if (!Directory.Exists(runDir))
        {
            return compiledProjects;
        }

        foreach (string file in Directory.EnumerateFiles(runDir, "*.txt"))
        {
            if (TryParseManifestLine(file) is { } project)
            {
                compiledProjects.Add(project);
            }
        }

        compiledProjects.Sort(static (a, b) =>
        {
            int c = StringComparer.Ordinal.Compare(a.SarifPath, b.SarifPath);
            if (c is not 0)
            {
                return c;
            }

            c = StringComparer.Ordinal.Compare(a.ProjectName, b.ProjectName);
            if (c is not 0)
            {
                return c;
            }

            return StringComparer.Ordinal.Compare(a.TargetFramework, b.TargetFramework);
        });
        return compiledProjects;
    }

    private static CompiledProject? TryParseManifestLine(string file)
    {
        string? line;
        try
        {
            line = File.ReadAllText(file).Trim();
        }
        catch (IOException)
        {
            return null;
        }
        if (string.IsNullOrEmpty(line))
        {
            return null;
        }

        string[] parts = line.Split('|');
        if (parts.Length is not 3 and not 4)
        {
            return null;
        }

        string projectName = parts[0];
        string tfm = parts[1];
        string sarifPath = parts[2];
        string? projectPath = parts.Length is 4 ? parts[3] : null;
        if (string.IsNullOrEmpty(projectName) || string.IsNullOrEmpty(tfm) || string.IsNullOrEmpty(sarifPath))
        {
            return null;
        }

        return new CompiledProject(projectName, tfm, sarifPath, projectPath);
    }

    public static List<string> FirstErrors(string output, int count)
    {
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        List<string> matches = [];
        foreach (Match m in ErrorLineRegex.Matches(output))
        {
            string line = m.Value.Trim();
            if (!seen.Add(line))
            {
                continue;
            }

            matches.Add(line);
            if (matches.Count >= count)
            {
                break;
            }
        }
        if (matches.Count > 0)
        {
            return matches;
        }

        List<string> tail = [];
        foreach (string line in output.Split('\n'))
        {
            string trimmed = line.TrimEnd('\r');
            if (!string.IsNullOrWhiteSpace(trimmed) && seen.Add(trimmed))
            {
                tail.Add(trimmed);
            }
        }

        if (tail.Count <= count)
        {
            return tail;
        }

        return tail.GetRange(tail.Count - count, count);
    }

    [GeneratedRegex(@"^[^\r\n]*?:\s*error\s+[A-Z]+\d+\s*:[^\r\n]*\r?$", RegexOptions.Multiline | RegexOptions.NonBacktracking)]
    private static partial Regex ErrorLineRegex { get; }
}