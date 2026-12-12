using Sy11a.Gate.Affected;
using Sy11a.Git.Inputs;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// A hand-written <see cref="IGitReader"/>: it answers from its properties and records the refs it was asked for.
/// </summary>
internal sealed class FakeGitReader : IGitReader
{
    public string? Branch { get; init; } = "feature/x";

    public string? DefaultBaseRef { get; init; } = "origin/master";

    public bool DefaultBaseDeclared { get; init; } = true;

    public string? FailWith { get; init; }

    public Exception? DefaultBaseRefThrows { get; init; }

    public string? RefuseWith { get; init; }

    public bool CommitPushed { get; init; }

    public bool PushedCheckFails { get; init; }

    /// <summary>
    /// When set, only these commits are pushed (<see cref="CommitPushed"/> is ignored).
    /// </summary>
    public IReadOnlyCollection<string>? PushedShas { get; init; }

    /// <summary>
    /// The commits <see cref="IsCommitPushedAsync"/> was asked about, in order.
    /// </summary>
    public List<string> PushedAsked { get; } = [];

    /// <summary>
    /// When set, <see cref="ReadFileAtAsync"/> throws a <see cref="GitReadException"/> with this message.
    /// </summary>
    public string? ReadFailsWith { get; init; }

    /// <summary>
    /// When set, <see cref="ReadFileAtAsync"/> throws this exception as it is (not a <see cref="GitReadException"/>).
    /// </summary>
    public Exception? ReadThrows { get; init; }

    /// <summary>
    /// When set, <see cref="ListFilesAtAsync"/> throws a <see cref="GitReadException"/> with this message.
    /// </summary>
    public string? ListFailsWith { get; init; }

    public IReadOnlyList<GitCommit> Commits { get; init; } = [];

    public IReadOnlyList<ChangedPath> Paths { get; init; } = [];

    public IReadOnlyDictionary<string, string> Files { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    public IReadOnlyList<string> HeadFiles { get; init; } = [];

    /// <summary>
    /// The files the base revision (sha "base") tracks; <see langword="null"/> means the same list as the head.
    /// </summary>
    public IReadOnlyList<string>? BaseFiles { get; init; }

    /// <summary>
    /// The revision the base files belong to: "base" for the tests that do not read a real repository, the object id of the
    /// base commit for the tests that do.
    /// </summary>
    public string BaseSha { get; init; } = "base";

    public List<string> MergeBaseRefs { get; } = [];

    /// <summary>
    /// The git reads asked for, in order: <c>list:sha</c> and <c>read:sha:path</c>.
    /// </summary>
    public List<string> Reads { get; } = [];

    public Task<string> ResolveShaAsync(string rev, CancellationToken ct)
    {
        ThrowIfFailing();
        return Task.FromResult("sha:" + rev);
    }

    public Task<string?> CurrentBranchAsync(CancellationToken ct) => Task.FromResult(Branch);

    public Task<bool> DefaultBaseIsDeclaredAsync(CancellationToken ct)
        => Task.FromResult(DefaultBaseDeclared);

    public Task<string?> DefaultBaseRefAsync(CancellationToken ct)
    {
        if (DefaultBaseRefThrows is not null)
        {
            throw DefaultBaseRefThrows;
        }

        return Task.FromResult(DefaultBaseRef);
    }

    public Task<string> MergeBaseAsync(string a, string b, CancellationToken ct)
    {
        MergeBaseRefs.Add(a);
        return Task.FromResult("merge-base:" + a);
    }

    public Task<IReadOnlyList<GitCommit>> CommitsAsync(string baseSha, string headSha, CancellationToken ct)
        => Task.FromResult(Commits);

    public Task<IReadOnlyList<ChangedPath>> ChangedPathsAsync(string baseSha, string headSha, CancellationToken ct)
        => Task.FromResult(Paths);

    public Task<bool> IsCommitPushedAsync(string sha, CancellationToken ct)
    {
        PushedAsked.Add(sha);
        if (PushedCheckFails)
        {
            throw new GitReadException("push state unknown", new AffectedException("push state unknown"));
        }

        return Task.FromResult(PushedShas is null ? CommitPushed : PushedShas.Contains(sha, StringComparer.Ordinal));
    }

    public Task<bool> IsBranchPushedAsync(string branch, CancellationToken ct) => Task.FromResult(false);

    public Task<string?> ReadFileAtAsync(string sha, string path, CancellationToken ct)
    {
        Reads.Add("read:" + sha + ":" + path);
        if (ReadThrows is not null)
        {
            throw ReadThrows;
        }

        if (ReadFailsWith is not null)
        {
            throw new GitReadException(ReadFailsWith, new AffectedException(ReadFailsWith));
        }

        return Task.FromResult(Files.TryGetValue(sha + ":" + path, out string? text) ? text : null);
    }

    public Task<IReadOnlyList<string>> ListFilesAtAsync(string sha, CancellationToken ct)
    {
        Reads.Add("list:" + sha);
        if (ListFailsWith is not null)
        {
            throw new GitReadException(ListFailsWith, new AffectedException(ListFailsWith));
        }

        return Task.FromResult(BaseFiles is not null && string.Equals(sha, BaseSha, StringComparison.Ordinal) ? BaseFiles : HeadFiles);
    }

    private void ThrowIfFailing()
    {
        if (RefuseWith is not null)
        {
            throw new GitReadException(RefuseWith, new GitCommandRefusedException(RefuseWith));
        }

        if (FailWith is null)
        {
            return;
        }

        throw new GitReadException(FailWith, new AffectedException(FailWith));
    }
}
