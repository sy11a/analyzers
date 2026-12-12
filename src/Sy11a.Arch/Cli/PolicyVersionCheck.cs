using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// SY-POLICYVERSION (lockstep with Sy11a.Analyzers and sy11a-lint
// (review 2026-10-14)):
// consumers carry `sy11a.arch` in `.config/dotnet-tools.json` at the same
// version they pin Sy11a.Analyzers and sy11a-lint, and the tool refuses a
// solution where a project's `Sy11aAnalyzersVersion` does not match the
// version the tool was built against. The shape mirrors
// `RepositoryChecks.ScanPolicyVersion` in sy11a-lint
// (`src/Sy11a.Lint/Report/RepositoryChecks.cs`) and uses the same rule id.
//
// Empty values are skipped: a project that does not record
// `Sy11aAnalyzersVersion` does not apply the policy at all, which is
// sy11a-lint's SY-NOPOLICY and has its own check; this check is the
// lockstep version.
//
// A pure function: no MSBuild, no I/O. The CLI wires the inputs (the
// embedded `Sy11aPackageVersion` from `EmbeddedPackageVersion`, and the
// per-project values the load child's evaluation recorded,
// `IProjectEvaluation.GetProperty`).
internal static class PolicyVersionCheck
{
    internal const string PolicyVersionRuleId = "SY-POLICYVERSION";

    public static ToolProblem? Evaluate(
        string expected,
        IReadOnlyList<(string ProjectName, string Version)> observed)
    {
        if (string.IsNullOrEmpty(expected))
        {
            return new ToolProblem(
                PolicyVersionRuleId,
                "sy11a-arch has no embedded Sy11aPackageVersion; sy11a-arch and Sy11a.Analyzers must ship at the same version");
        }

        List<(string ProjectName, string Version)> mismatches = [];
        foreach ((string projectName, string version) in observed)
        {
            if (string.IsNullOrEmpty(version)
                || string.Equals(version, expected, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            mismatches.Add((projectName, version));
        }

        if (mismatches.Count is 0)
        {
            return null;
        }

        mismatches.Sort(static (left, right) => string.CompareOrdinal(left.ProjectName, right.ProjectName));

        List<string> descriptions = [];
        foreach ((string projectName, string version) in mismatches)
        {
            descriptions.Add($"{projectName} uses Sy11a.Analyzers {version}");
        }

        string message = string.Join("; ", descriptions)
            + $"; sy11a-arch is {expected}; use matching versions of Sy11a.Analyzers and sy11a-arch";
        return new ToolProblem(PolicyVersionRuleId, message);
    }
}