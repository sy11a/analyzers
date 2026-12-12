using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Check;

// Decision 0009: the policy-closure hash gate between the restore and the
// sandboxed build. The scan-time trust checks (PackageLocation,
// PackageSignatureTrust) hash analyzer files only after the build ran, so a
// swap made while the restore was running would already be loaded by then.
// This gate runs once, right after the restore succeeded: it hashes every
// trusted analyzer file of the policy's packages against the embedded closure
// (PostRestoreClosureCheck) and turns any mismatch into the SY-TRUST problem
// the caller reports as the same problems-only report a failed restore
// returns - the build never runs. Since #962's delta the gate also
// refuses - FIRST, before anything else it does, the policy/trust
// early paths included (the delta-3 minors) - a link on any part of
// the path from the restore's throwaway root down to the run's
// effective packages root (VerifyEffectiveRootIsReal): the hashes are
// read THROUGH that path, and a link on it would leave the build's
// identity bind protecting the link, not its target.
//
// The gate lives outside CheckPipeline because that class sits at its
// SYA0103 coupling ceiling; a separate type keeps the new couplings
// (PolicyClosure, PostRestoreClosureCheck) off its budget. Only a 0001 run
// enters the closure half of the check: profile mode (request.Policy not
// null) has its own snapshot (InjectPolicy.Snapshot, taken between the
// inject and the build), and the hashing needs valid trust roots - the
// packages root it hashes is a trust root. The #962 link walk is the
// exception (delta-3): it runs before those early paths, so its answer
// never depends on them. A malformed embedded closure is the SY-MANIFEST
// exit-2 condition, handled like ProfileBuild.ReadClosure handles it.
internal static class PostRestoreClosureGate
{
    // The embedded policy closure, or the SY-MANIFEST problem that stands in
    // for it: a malformed closure, or none at all - a gate build that did not
    // run the embed target cannot say there is nothing to verify against, so
    // the missing closure fails closed (operator ruling for #472, decision
    // 0009). Shared with GateFilesCheck (#1369).
    internal static (PolicyClosure? Closure, ToolProblem? Problem) ReadEmbeddedClosure()
    {
        PolicyClosure? closure;
        try
        {
            closure = PolicyClosure.ReadFromAssembly(typeof(CheckPipeline).Assembly);
        }
        catch (InvalidOperationException ex)
        {
            return (null, new ToolProblem("SY-MANIFEST", ex.Message));
        }

        return closure is null
            ? (null, new ToolProblem("SY-MANIFEST", "sy11a-lint has no embedded policy closure; rebuild sy11a-lint against the current package"))
            : (closure, null);
    }

    // The SY-MANIFEST or SY-TRUST problem when the run must stop before any
    // build; null when the check passed or was skipped (no Policy, invalid
    // trust roots). A missing embedded closure resource is no longer
    // skipped but reported as SY-MANIFEST - a gate build that did not run
    // the embed target fails closed rather than passing (operator ruling
    // for #472, decision 0009). `home` (#962 delta, the Opus final round)
    // is the restore's $HOME plan BuildSandboxStage prepared: when its
    // throwaway covered the run's packages root, the path from the
    // throwaway root down to the effective root is walked for links
    // (VerifyEffectiveRootIsReal) BEFORE anything else the gate does -
    // before the policy/trust early return below and before the closure
    // is hashed (the delta-3 minors: the walk's answer must not depend
    // on those early paths); null (the warm case, the probe, the
    // pre-#962 callers) walks nothing, and the host-configured root
    // keeps today's behaviour exactly.
    internal static ToolProblem? Verify(BuildRequest request, RestoreHome? home = null)
    {
        // #962 delta (the Opus final round, the delta-3 minors): the
        // link walk comes FIRST - before the policy/trust early return
        // and before any hashing. Verify hashes THROUGH the path from
        // the throwaway root down to the effective root, and
        // IsLinkFree checks only the parts below the root it is
        // handed, so a link ON that path - `packages` inside the
        // restore's writable throwaway, pointing at a directory
        // writable from both sandboxes - would pass every hash and
        // leave the build's identity ro-bind protecting the link, not
        // its target: a target running before Csc swaps the DLL and
        // puts it back, past this gate. Fail closed first, naming the
        // linked component and both of its spellings.
        if (PostRestoreClosureCheck.VerifyEffectiveRootIsReal(home) is { } linkProblem)
        {
            return linkProblem;
        }

        if (request.Policy is not null || !request.Trust.Valid)
        {
            return null;
        }

        (PolicyClosure? closure, ToolProblem? manifestProblem) = ReadEmbeddedClosure();
        if (closure is null)
        {
            return manifestProblem;
        }

        // M-3 (#962 review): the gate hashes the run's EFFECTIVE packages
        // root (TrustRoots.EffectivePackagesRoot). When the restore's
        // .nuget throwaway covered the host's root - the default
        // ~/.nuget/packages layout on a cold or partial host - the files
        // the restore wrote, the only ones the closure is about, live in
        // the throwaway and the real root is empty of them by
        // construction; the warm case and a root outside $HOME keep the
        // host root (the member defaults to Trust.PackagesRoot there).
        return PostRestoreClosureCheck.Verify(closure, request.Trust.EffectivePackagesRoot, request.SelfPolicy);
    }
}
