using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// #1419: the repository as the gate judges it, pinned by the parent BEFORE
// the first sandboxed step of a load. The restore and the load child run
// repository code (restore-time and design-time targets, inline tasks,
// source generators) with the repository bound writable, and the gate reads
// architecture.yaml, the hand-written sources (the rebuild, jscpd) and the
// working tree (the --affected change set) only after them. Without the pin
// such code could add an allow rule to the manifest or rewrite a source, and
// the gate would judge the weakened tree and report a false green against
// the committed one.
//
// The pinned set is the working tree as RepositoryPinFiles lists it (in a
// git repository the files git sees, tracked plus untracked and not
// ignored) and architecture.yaml at the repository root whatever its git
// state, each with its fingerprint (PinnedFileFingerprint). An entry the
// pin cannot read or stat refuses the pin: it would pin nothing. After the
// sandboxed steps the parent fingerprints the same paths again; any
// difference - a changed byte, a file gone or made, a link retargeted, a
// file swapped for another kind - refuses the load as SY-SANDBOX, fail
// closed, never retried. The root manifest is read once at pin time
// (PinnedManifest): the bytes it hashes are the bytes it judges, and the
// state of a read that answered none (missing, a link, past the bound) is
// reported as SY-MANIFEST from the pin (LoadOutcome.Ok.PinnedManifest), so
// nothing reads it again.
//
// Limits of the check. It holds against the sandboxed steps' own processes:
// bwrap's PID namespace ends with the child. It does not hold against a
// process that outlives them on the host. The restore no longer shares the
// host's network (#1438 part b: pasta's namespace of its own), so code in
// it cannot reach the host's abstract sockets (an X server, XTEST, a
// session bus) to have a host process started that writes later; a host
// service reachable on the host's non-loopback addresses stays a named
// residual of decision 0009.
// And the reads after the check are fresh reads (the sources through the
// rebuild's FileTextLoader, jscpd, GitChanges): a writer outside the run
// (such a host process, another gate run's sandbox) can change them in the
// window between the check and the read. A profile-mode manifest lives in the
// workspace, outside the repository and so outside the pin, but not out of
// the sandboxed code's reach (a workspace outside $HOME and /tmp stays
// writable under `--dev-bind / /`): it is read before the load and judged
// from those bytes instead (ProfileManifestText), and the pin holds it,
// gate.json and verdicts.yaml as extra absolute paths (Holding), so code
// that rewrites them for a later run fails the run it ran in. A read-only
// bind of the workspace in every sandbox would be the stronger answer.
//
// Not pinned, on purpose: ignored files (bin/, obj/, artifacts/), untracked
// files under a bin or obj directory, and outside git every bin or obj
// directory at any depth (RepositoryPinFiles: a Compile source such as
// src/obj/Hand.cs there is not pinned), which the build writes by design;
// the .git directory; and new files, and what the sandboxed evaluation
// chooses to list (#1369 Q4). A new file is not harmless: an untracked
// .editorconfig or .globalconfig with generated_code = true can hide
// hand-written code from the rules. Decision 0009 names these residuals.
internal sealed class RepositoryPin
{
    private const string ManifestFileName = "architecture.yaml";

    private readonly string _repositoryRoot;

    // The repository's entries, repository-relative.
    private readonly IReadOnlyList<KeyValuePair<string, string>> _fingerprints;

    // The profile workspace's files (Holding), absolute.
    private readonly IReadOnlyList<KeyValuePair<string, string>> _workspaceFingerprints;

    // The root manifest as the pin read it (PinnedManifest): its text, or
    // the SY-MANIFEST problem of a read that answered no bytes. Null only on
    // a pin that was refused.
    private readonly PinnedManifest? _manifest;

    private RepositoryPin(
        string repositoryRoot,
        IReadOnlyList<KeyValuePair<string, string>> fingerprints,
        IReadOnlyList<KeyValuePair<string, string>> workspaceFingerprints,
        PinnedManifest? manifest,
        LoadOutcome.Failed? failure)
    {
        _repositoryRoot = repositoryRoot;
        _fingerprints = fingerprints;
        _workspaceFingerprints = workspaceFingerprints;
        _manifest = manifest;
        Failure = failure;
    }

    // The SY-SANDBOX refusal of a load whose tree could not be pinned, null
    // when the pin was taken: a tree the gate cannot pin is a tree it cannot
    // hold the sandboxed steps to.
    public LoadOutcome.Failed? Failure { get; }

    // The pin of the repository now; a listing that failed is a pin whose
    // Failure is set. The listing and the fingerprints are timed as their
    // own phases (LoadPhases.PinList, LoadPhases.Pin), as the other steps of
    // the load time themselves.
    public static async Task<RepositoryPin> TakeAsync(string repositoryRoot, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        (IReadOnlyList<string> listed, string? refusal) = await PhaseTiming.TimeAsync(LoadPhases.PinList, async () => await RepositoryPinFiles.ListAsync(repositoryRoot, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        if (refusal is not null)
        {
            return Refused(repositoryRoot, refusal);
        }

        return PhaseTiming.Time(LoadPhases.Pin, () => Fingerprinted(repositoryRoot, listed, cancellationToken));
    }

    // This pin, also holding the profile workspace's files (absolute paths,
    // ProfileLoad.PinnedWorkspaceFiles): a file that is absent pins its
    // absence (verdicts.yaml is optional; a missing manifest is reported as
    // SY-MANIFEST), one that cannot be read or stat'ed refuses the pin.
    public RepositoryPin Holding(IReadOnlyList<string> workspaceFiles, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workspaceFiles);
        if (Failure is not null || workspaceFiles.Count is 0)
        {
            return this;
        }

        SortedDictionary<string, string> fingerprints = [with(StringComparer.Ordinal)];
        foreach (string path in workspaceFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string fingerprint = PinnedFileFingerprint.Of(path);
            if (!PinnedFileFingerprint.Pins(fingerprint) && !PinnedFileFingerprint.IsGone(fingerprint))
            {
                return Refused(_repositoryRoot, $"{path} cannot be read or stat'ed");
            }

            fingerprints[path] = fingerprint;
        }

        return new RepositoryPin(_repositoryRoot, _fingerprints, [.. fingerprints], _manifest, failure: null);
    }

    // Every listed entry must pin (PinnedFileFingerprint.Pins). The root
    // manifest is read once (PinnedManifest): its fingerprint is of the bytes
    // it was decoded from; it may be absent, and a read that answered no
    // bytes carries its SY-MANIFEST problem, unless the entry cannot be read
    // or stat'ed at all, which refuses the pin.
    private static RepositoryPin Fingerprinted(string repositoryRoot, IReadOnlyList<string> listed, CancellationToken cancellationToken)
    {
        SortedDictionary<string, string> fingerprints = [with(StringComparer.Ordinal)];
        foreach (string path in listed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string fingerprint = PinnedFileFingerprint.Of(PathHelper.CombineUnderRoot(repositoryRoot, path));
            if (!PinnedFileFingerprint.Pins(fingerprint))
            {
                return Refused(repositoryRoot, $"{path} cannot be read or stat'ed");
            }

            fingerprints[path] = fingerprint;
        }

        PinnedManifest manifest = PinnedManifest.Read(PathHelper.CombineUnderRoot(repositoryRoot, ManifestFileName), repositoryRoot);
        if (!PinnedFileFingerprint.Pins(manifest.Fingerprint) && !PinnedFileFingerprint.IsGone(manifest.Fingerprint))
        {
            return Refused(repositoryRoot, $"{ManifestFileName} cannot be read or stat'ed");
        }

        fingerprints[ManifestFileName] = manifest.Fingerprint;
        return new RepositoryPin(repositoryRoot, [.. fingerprints], [], manifest, failure: null);
    }

    private static RepositoryPin Refused(string repositoryRoot, string reason)
        => new(repositoryRoot, [], [], manifest: null, Refusal($"the repository cannot be pinned before the sandboxed load: {ShownText.Neutralise(reason)}"));

    // The batch with the pinned manifest on every Ok outcome when every
    // pinned file still has its fingerprint, else the SY-SANDBOX refusal
    // naming the first changed path (ordinal order, the repository's before
    // the workspace's). A failed batch passes through: it is exit 2 already;
    // a pin that was never taken refuses every batch. Timed as its own phase
    // (LoadPhases.PinCheck).
    public LoadBatchOutcome Check(LoadBatchOutcome batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batch);
        return PhaseTiming.Time(LoadPhases.PinCheck, () => CheckUntimed(batch, cancellationToken));
    }

    private LoadBatchOutcome CheckUntimed(LoadBatchOutcome batch, CancellationToken cancellationToken)
    {
        if (batch.Failure is not null)
        {
            return batch;
        }

        if (Failure is not null)
        {
            return LoadBatchOutcome.Of(Failure);
        }

        if (FirstChanged(_fingerprints, path => PathHelper.CombineUnderRoot(_repositoryRoot, path), cancellationToken) is { } changed)
        {
            return LoadBatchOutcome.Of(Changed(changed, "the repository"));
        }

        if (FirstChanged(_workspaceFingerprints, static path => path, cancellationToken) is { } changedInWorkspace)
        {
            return LoadBatchOutcome.Of(Changed(changedInWorkspace, "the workspace"));
        }

        return batch with { Loaded = [.. batch.Loaded.Select(ok => ok with { PinnedManifest = _manifest })] };
    }

    // The first pinned path whose fingerprint differs now, or null.
    private static string? FirstChanged(IReadOnlyList<KeyValuePair<string, string>> pinned, Func<string, string> fullPathOf, CancellationToken cancellationToken)
    {
        foreach ((string path, string fingerprint) in pinned)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.Equals(PinnedFileFingerprint.Of(fullPathOf(path)), fingerprint, StringComparison.Ordinal))
            {
                return path;
            }
        }

        return null;
    }

    private static LoadOutcome.Failed Changed(string path, string where)
        => Refusal($"the sandboxed restore or workspace load changed {ShownText.Neutralise(path)} in {where}; the gate judges the tree as it stood before repository code ran (#1419)");

    private static LoadOutcome.Failed Refusal(string reason) => new(reason, LoadOutcome.SandboxRuleId);
}
