using Sy11a.Gate;
using Sy11a.Gate.Verdicts;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Cli.Profile;

// The lint-side evidence-to-compilations translation for the profile
// verdict pass (case 0006 step 7 T3 part 1). Every project the build
// logger recorded is checked for the lint-specific rules
// (IsCsprojProject, FindCscTask, the "no Csc task -> skip silently" and
// "empty command line -> SY-EVIDENCE" rules, the compiler-path stripping
// in ExtractCscArguments, and ResolveProjectDirectory) and turned into
// a `CscInvocation`. The invocations are handed to
// `VerdictCompilations.BuildAsync`, which is where the Roslyn-using
// parsing, source reading and compilation building happen. The gate
// returns a `VerdictProblem` for each parse failure; the lint turns
// those into `SY-EVIDENCE` profile problems with the same message
// text the old code produced.
//
// `ProfileCompilations` is a Roslyn-free `internal static` helper: it
// does not inherit from `VerdictCompilations`, does not wrap one, and
// does not name `Compilation` / `SyntaxTree` / `ISymbol`. The
// architecture gate strips `roslyn-compiler` from the `LintCliProfile`
// rule; this file's only Roslyn-using dependency is the helper call
// to `VerdictCompilations.BuildAsync`, which lives in `GateVerdicts`
// (a layer the manifest already permits). The returned
// `VerdictCompilations` is threaded through `ProfileVerdictPass` so
// the verdict pass can read its `KeyAt` / `CheckAll` without ever
// touching a Roslyn type in this assembly.
//
// A project context whose `Csc` task recorded no command line is a
// `SY-EVIDENCE` profile problem (the existing problems-win rule routes
// the run to exit 2); a context that has no `Csc` task at all (an
// outer cross-targeting build with an empty `TargetFramework`, or a
// project with no sources) is skipped silently — the verdict pass
// cannot cover it, but neither can the other evidence.
internal static class ProfileCompilations
{
    // The lint's entry point for the verdict pass: walk the build
    // logger's BuildEvidence, build a `CscInvocation` per project
    // context (skipping silently where the lint rules say so, raising
    // `SY-EVIDENCE` ProfileProblem for the cases that must fail
    // closed), call `VerdictCompilations.BuildAsync` for the
    // Roslyn-using parse + compile pass, then map the returned
    // `VerdictProblem`s back to `ProfileProblem`s with today's message
    // text.
    public static async Task<VerdictCompilations> BuildAsync(
        BuildEvidence evidence, string repositoryRoot, List<ProfileProblem> problems, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(problems);

        List<CscInvocation> invocations = CollectInvocations(evidence, problems);
        VerdictCompilations verdict = await VerdictCompilations.BuildAsync(invocations, repositoryRoot, VerdictCompilations.ReferenceMode.Load, cancellationToken).ConfigureAwait(false);
        return WithProblems(verdict, problems);
    }

    // The census's entry (#494 item 2): the same invocations, parsed the same
    // way, but the compilations carry trees only and no metadata references.
    // The census needs each project's language version from its Csc command
    // line and a syntax-only count, never a symbol.
    public static async Task<VerdictCompilations> BuildSyntaxOnlyAsync(
        BuildEvidence evidence, string repositoryRoot, List<ProfileProblem> problems, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(problems);

        List<CscInvocation> invocations = CollectInvocations(evidence, problems);
        VerdictCompilations verdict = await VerdictCompilations.BuildAsync(invocations, repositoryRoot, VerdictCompilations.ReferenceMode.Skip, cancellationToken).ConfigureAwait(false);
        return WithProblems(verdict, problems);
    }

    private static List<CscInvocation> CollectInvocations(BuildEvidence evidence, List<ProfileProblem> problems)
    {
        List<CscInvocation> invocations = [];
        foreach (BuildEvidenceProject project in evidence.Projects)
        {
            string projectName = Path.GetFileNameWithoutExtension(project.ProjectPath);
            string tfm = project.TargetFramework;

            if (!IsCsprojProject(project.ProjectPath))
            {
                continue;
            }

            BuildEvidenceTask? cscTask = FindCscTask(project);
            if (cscTask is null)
            {
                // No Csc task at all in this context — skip silently.
                continue;
            }

            if (string.IsNullOrEmpty(cscTask.CommandLine))
            {
                // Csc task ran but recorded no command line (the build logger
                // captures TaskCommandLineEventArgs only when csc emits it; a
                // silent csc would otherwise hide a missing compiler
                // invocation). The verdict pass cannot reconstruct what was
                // compiled, so the gate fails closed via SY-EVIDENCE.
                problems.Add(EmptyCscProblem(projectName, tfm));
                continue;
            }

            string[]? cscArgs = ExtractCscArguments(cscTask.CommandLine, projectName, tfm, problems);
            if (cscArgs is null)
            {
                continue;
            }

            string projectDirectory = ResolveProjectDirectory(project);
            invocations.Add(new CscInvocation(projectName, tfm, projectDirectory, cscArgs));
        }

        return invocations;
    }

    private static VerdictCompilations WithProblems(VerdictCompilations verdict, List<ProfileProblem> problems)
    {
        foreach (VerdictProblem vp in verdict.Problems)
        {
            problems.Add(new ProfileProblem(
                EvidenceCrossCheck.EvidenceProblemId,
                vp.Message));
        }

        return verdict;
    }

    private static bool IsCsprojProject(string projectPath)
        => Path.GetExtension(projectPath).Equals(".csproj", StringComparison.OrdinalIgnoreCase);

    // The command line the logger records starts with the binary that
    // ran csc (the SDK's bincore/csc, a `dotnet exec` csc.dll, or
    // `/usr/bin/csc`); the first `csc[.dll|.exe]` is the boundary
    // between the host invocation and the compiler arguments. Reuses the
    // lint's command-line tokenizer (the same MSBuild-style rules
    // CompilerChecks already encoded for the SY-BUILDPROP audit).
    private static string[]? ExtractCscArguments(string commandLine, string projectName, string tfm, List<ProfileProblem> problems)
    {
        string[] tokens = CompilerChecks.TokenizeCommandLine(commandLine);
        int compilerEnd = -1;
        for (int i = 0; i < tokens.Length; i++)
        {
            string fileName = Path.GetFileName(tokens[i]);
            if (string.Equals(fileName, "csc.dll", StringComparison.OrdinalIgnoreCase)
                || string.Equals(fileName, "csc.exe", StringComparison.OrdinalIgnoreCase)
                || string.Equals(fileName, "csc", StringComparison.OrdinalIgnoreCase))
            {
                compilerEnd = i;
                break;
            }
        }

        if (compilerEnd < 0)
        {
            problems.Add(new ProfileProblem(
                EvidenceCrossCheck.EvidenceProblemId,
                $"{projectName} ({tfm}) Csc command line has no compiler invocation; verdicts cannot be checked"));
            return null;
        }

        string[] cscArgs = new string[tokens.Length - compilerEnd - 1];
        Array.Copy(tokens, compilerEnd + 1, cscArgs, 0, cscArgs.Length);
        return cscArgs;
    }

    private static ProfileProblem EmptyCscProblem(string projectName, string tfm)
    {
        return new ProfileProblem(
            EvidenceCrossCheck.EvidenceProblemId,
            $"{projectName} ({tfm}) has no recorded Csc command line; verdicts cannot be checked");
    }

    private static BuildEvidenceTask? FindCscTask(BuildEvidenceProject project)
    {
        foreach (BuildEvidenceTask task in project.Tasks)
        {
            if (string.Equals(task.TaskName, "Csc", StringComparison.OrdinalIgnoreCase))
            {
                return task;
            }
        }

        return null;
    }

    private static string ResolveProjectDirectory(BuildEvidenceProject project)
    {
        if (project.Properties.TryGetValue("MSBuildProjectDirectory", out string? dir) && !string.IsNullOrEmpty(dir))
        {
            return Path.GetFullPath(dir).Replace('\\', '/');
        }

        return (Path.GetDirectoryName(Path.GetFullPath(project.ProjectPath)) ?? string.Empty).Replace('\\', '/');
    }
}