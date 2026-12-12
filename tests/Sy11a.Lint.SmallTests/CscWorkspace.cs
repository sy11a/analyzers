using Sy11a.Gate.Verdicts;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// A temporary repository root with source files on disk and hand-built Csc invocations over them, for the tests that
/// go through <see cref="VerdictCompilations.BuildAsync"/> the way the lint's profile run does.
/// </summary>
internal sealed class CscWorkspace : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("sy11a-csc-ws-").FullName;

    public void Dispose() => Directory.Delete(Root, recursive: true);

    public string FullPath(string relativePath) => Path.Combine(Root, relativePath);

    public void Write(string relativePath, string content)
    {
        string full = FullPath(relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    /// <summary>
    /// One Csc invocation of <paramref name="project"/> over the files (repository-relative); <paramref name="defines"/>
    /// are the preprocessor symbols of its target framework. With <paramref name="withReferences"/> false it references
    /// nothing, so every framework type is unbound.
    /// </summary>
    public CscInvocation Invocation(string project, string targetFramework, string[] files, string[]? defines = null, bool withReferences = true)
    {
        List<string> arguments = ["/noconfig", "/target:library", "/out:" + Path.Combine(Root, "obj", project + ".dll")];
        if (withReferences)
        {
            string runtime = typeof(object).Assembly.Location;
            arguments.Add("/reference:" + runtime);
            arguments.Add("/reference:" + Path.Combine(Path.GetDirectoryName(runtime)!, "System.Runtime.dll"));
        }

        if (defines is not null)
        {
            arguments.AddRange(defines.Select(define => "/define:" + define));
        }

        arguments.AddRange(files.Select(file => FullPath(file)));
        return new CscInvocation(project, targetFramework, Path.Combine(Root, project).Replace('\\', '/'), arguments);
    }

    public async Task<VerdictCompilations> BuildAsync(params CscInvocation[] invocations)
    {
        VerdictCompilations compilations = await VerdictCompilations.BuildAsync(invocations, Root, VerdictCompilations.ReferenceMode.Load, TestContext.Current.CancellationToken);
        Assert.Empty(compilations.Problems);
        return compilations;
    }

    public async Task<VerdictCompilations> BuildSyntaxOnlyAsync(params CscInvocation[] invocations)
    {
        VerdictCompilations compilations = await VerdictCompilations.BuildAsync(invocations, Root, VerdictCompilations.ReferenceMode.Skip, TestContext.Current.CancellationToken);
        Assert.Empty(compilations.Problems);
        return compilations;
    }
}
