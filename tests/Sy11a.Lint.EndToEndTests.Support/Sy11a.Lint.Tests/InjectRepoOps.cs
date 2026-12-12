namespace Sy11a.Lint.Tests;

/// <summary>
/// Edits of the shared profile fixture repository that the inject end-to-end tests need: rewriting the committed base, adding
/// code to the old file, and reading what a run left in the tree.
/// </summary>
public static class InjectRepoOps
{
    public const string Legacy = "App/Legacy.cs";

    /// <summary>
    /// A Directory.Build.props that references nothing: the repository has no analyzer package of its own.
    /// </summary>
    public const string BareProps = "<Project />\n";

    /// <summary>
    /// Writes the repository's build files, commits them and moves <c>base</c> there, so they are part of the code the run
    /// measures changes against.
    /// </summary>
    public static async Task PrepareBaseAsync(ProfileRepoFixture repo, string directoryBuildProps, params (string Path, string Content)[] more)
    {
        repo.Write("Directory.Build.props", directoryBuildProps);
        foreach ((string path, string content) in more)
        {
            repo.Write(path, content);
        }

        _ = await Git.RunAsync(repo.Root, "add", "-A");
        _ = await Git.RunAsync(repo.Root, "commit", "-q", "-m", "inject test base");
        _ = await Git.RunAsync(repo.Root, "branch", "-f", "base", "HEAD");
    }

    /// <summary>
    /// Adds the member before the closing brace of the old file's class; returns the 1-based line it starts on.
    /// </summary>
    public static int AddToLegacy(ProfileRepoFixture repo, params string[] memberLines)
    {
        List<string> lines = [.. repo.ReadLines(Legacy)];
        int closing = lines.FindLastIndex(l => l is "}");
        lines.InsertRange(closing, [string.Empty, .. memberLines]);
        repo.WriteLines(Legacy, lines);
        return closing + 2;
    }

    /// <summary>
    /// Clears what earlier tests left in the workspace next to gate.json (probe output, markers, the house BannedSymbols.txt).
    /// </summary>
    public static void CleanWorkspace(ProfileRepoFixture repo)
    {
        foreach (string entry in Directory.GetFileSystemEntries(repo.Workspace))
        {
            if (string.Equals(Path.GetFileName(entry), "gate.json", StringComparison.Ordinal))
            {
                continue;
            }

            if (Directory.Exists(entry))
            {
                Directory.Delete(entry, recursive: true);
            }
            else
            {
                File.Delete(entry);
            }
        }
    }

    /// <summary>
    /// Every file in the repository's tree, repository-relative with '/', except git's own.
    /// </summary>
    public static string[] Files(ProfileRepoFixture repo)
    {
        return
        [
            .. Directory.EnumerateFiles(repo.Root, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(repo.Root, f).Replace('\\', '/'))
                .Where(f => !f.StartsWith(".git/", StringComparison.Ordinal)),
        ];
    }

    /// <summary>
    /// <c>git status --porcelain --ignored</c> as lines.
    /// </summary>
    public static async Task<string[]> StatusAsync(ProfileRepoFixture repo)
    {
        string output = await Git.RunAsync(repo.Root, "status", "--porcelain", "--ignored");
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>
    /// An MSBuild file for the repository's Directory.Build.targets that records, after the inject's own target ran and
    /// right before CoreCompile, the analyzers and the analyzer config files the compiler gets (the inputs of the Csc task) in <c>&lt;project&gt;/obj/probe.txt</c>. The file goes under the project's obj/ because the sandboxed build (decision 0009) sees a closed /tmp, so a file written into the workspace never reaches the host.
    /// </summary>
    public static string ProbeTargets()
    {
        return """
            <Project>
              <Target Name="RepositoryProbe" BeforeTargets="CoreCompile" DependsOnTargets="_Sy11aInjectFinal" Condition="'$(Language)' == 'C#'">
                <WriteLinesToFile File="$(MSBuildProjectDirectory)/obj/probe.txt" Overwrite="true"
                                  Lines="@(Analyzer->'analyzer|%(FullPath)');@(EditorConfigFiles->'config|%(FullPath)')" />
              </Target>
            </Project>
            """;
    }

    /// <summary>
    /// The lines the probe target wrote for a project.
    /// </summary>
    public static string[] ReadProbe(ProfileRepoFixture repo, string project)
    {
        string path = repo.FullPath(project + "/obj/probe.txt");
        Assert.True(File.Exists(path), $"the probe target did not run for {project}: {path} does not exist.");
        return File.ReadAllLines(path);
    }
}
