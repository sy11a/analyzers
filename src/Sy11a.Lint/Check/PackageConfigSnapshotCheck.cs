using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Check;

// Per issue #591: a package globalconfig sits at the trusted package location and
// the file the gate reads at scan time carries the audited hash, but the trust
// check read tampered bytes (tampered when ConfigFileScanTrustCheck read it,
// restored before the disk-based trust read). The location trust and the disk
// trust both say "yes, this is the audited package file"; the snapshot says "no,
// the bytes the trust check read are not the audited ones". Without a dedicated
// check the report would simply scan the file as a consumer config and drop the
// discrepancy silently - the gate's decision would be "this is the package's own
// file", exactly what the tamper hides.
//
// The window this check closes is "tampered when Verify read it, restored
// afterwards". A restore BEFORE Verify is already SY-TRUST in dotnet mode via the
// compile-time hash inside ConfigFileScanTrustCheck (the compile-time hash
// disagrees with the scan-time hash), and is a residual in msbuild mode
// only a sandbox closes. In msbuild mode the snapshot is the gate's scan-time
// read, not a proven compiler input - the failure text below is phrased against
// the trust check's bytes on purpose. Both the cache / self-policy branch and
// the inject branch now decide on the snapshot, so the residual no longer
// disappears in the inject path either. Own type so CheckPipeline stays under
// the SYA0103 coupling cap.
internal static class PackageConfigSnapshotCheck
{
    // Refuses a package config file the location + disk trust accepts but the
    // snapshot's hash refuses - the tamper/restore residual. A path the snapshot
    // does not hold is skipped first: ConfigFileScanTrustCheck already reports
    // such a file as unreadable, and labelling it here as a hash mismatch would
    // double-count the same failure with the wrong reason. The failure rows
    // and the problem go through ConfigFileScanTrustCheck.FailureRow and
    // .ToTrustProblem (path, project label, tfm, reason) so the two checks
    // produce ToolProblems a reader can grep the same way, with the project
    // label spelled project.ProjectPath ?? project.ProjectName exactly as
    // the existing scan-time check spells it.
    internal static ToolProblem? Verify(
        IReadOnlyList<CompiledProject> projects,
        TrustRoots trust,
        string repositoryRoot,
        bool selfPolicy,
        InjectPolicy? inject,
        ConfigFileSnapshot snapshot)
    {
        List<string> failures = [];

        foreach (CompiledProject project in projects)
        {
            string projectLabel = project.ProjectPath ?? project.ProjectName;
            foreach (string path in project.ConfigFiles)
            {
                if (!snapshot.TryGetHash(path, out _))
                {
                    continue;
                }

                bool trustedOnDisk = PackageLocation.IsPackageFile(
                    trust, repositoryRoot, selfPolicy, project, path, inject, configFiles: null);
                if (!trustedOnDisk)
                {
                    continue;
                }

                bool trustedBySnapshot = PackageLocation.IsPackageFile(
                    trust, repositoryRoot, selfPolicy, project, path, inject, configFiles: snapshot);
                if (trustedBySnapshot)
                {
                    continue;
                }

                failures.Add(ConfigFileScanTrustCheck.FailureRow(path, projectLabel, project.TargetFramework,
                    "the bytes the trust check read are not the audited package file"));
            }
        }

        return ConfigFileScanTrustCheck.ToTrustProblem("package config files do not match the audited package: ", failures);
    }
}
