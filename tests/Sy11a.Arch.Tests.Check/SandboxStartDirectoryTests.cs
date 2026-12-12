using System.Runtime.Versioning;
using Sy11a.Arch.Cli;
using Sy11a.Gate;
using static Sy11a.Arch.Tests.OfflineConsumer;

namespace Sy11a.Arch.Tests;

/// <summary>
/// #1473: the sandboxed restore and the load child start in the repository root (<see cref="ToolSandboxPlan.WorkingDirectory"/>),
/// not in the caller's working directory. The caller's folder is no bind of either plan, and under a folder the sandbox closes
/// with a tmpfs - here <c>&lt;home&gt;/.cache</c>, as local-ci's checkout under <c>~/.cache/sy11a-ci</c> - bwrap failed with
/// <c>Can't chdir</c> and the load was SY-SANDBOX. The row hands the loader that working directory as its argument (the
/// process-wide current directory stays untouched) and runs the real restore and load child under a real bwrap. The
/// environment (<c>HOME</c>, <c>XDG_CACHE_HOME</c>, <c>TMPDIR</c>) is process wide: the class runs in the non-parallel
/// environment collection and puts every variable back. Linux only (decision 0009). On the commit before the fix (1023e383c,
/// which closes <c>&lt;home&gt;/.cache</c>) the row fails: the restore's bwrap could not chdir into the caller's folder.
/// </summary>
[Collection(EnvironmentCollection.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class SandboxStartDirectoryTests : IDisposable
{
    // A restore-time target that records the folder the restore's MSBuild was started in.
    private const string RestoreStartTarget =
        "  <Target Name=\"RecordRestoreStart\" BeforeTargets=\"Restore;_GenerateRestoreGraphProjectEntry\">\n"
        + "    <WriteLinesToFile File=\"$(MSBuildProjectDirectory)/restore.start\" Lines=\"$(MSBuildStartupDirectory)\" Overwrite=\"true\" />\n"
        + "  </Target>\n";

    private readonly WarmHomeEnvironment _environment = new();

    public void Dispose() => _environment.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Repository => _environment.Temp.Combine("repo");

    [Fact]
    public async Task ALoadCalledFromAFolderUnderTheClosedHomeCache_RestoresAndLoadsFromTheRepositoryRootAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(Repository);
        string caller = Directory.CreateDirectory(Path.Combine(_environment.Home, ".cache", "sy11a-ci", "wt-pr", "bin")).FullName;
        _ = _environment.Temp.WriteFile("repo/App/Thing.cs", "namespace App\n{\n    public class Thing\n    {\n    }\n}\n");
        string project = _environment.Temp.WriteFile("repo/App/App.csproj", Project(RestoreStartTarget));

        using IDisposable tool = LoadChildProcess.UseToolAssembly(ArchTool.ToolPath);

        LoadOutcome outcome = await SolutionLoader.LoadAsync(project, caller, Repository, globalProperties: null, workspace: null, Token);

        Assert.True(outcome is LoadOutcome.Ok, "the load failed: " + (outcome as LoadOutcome.Failed)?.Reason);
        string root = Assert.IsType<string>(PathHelper.ResolveFinal(ToolSandboxPlan.WorkingDirectory(Repository)));
        string started = (await File.ReadAllTextAsync(_environment.Temp.Combine("repo", "App", "restore.start"), Token)).Trim();
        Assert.Equal(root, started, StringComparer.Ordinal);
    }
}
