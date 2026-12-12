using Sy11a.Git.Inputs;

namespace Sy11a.Git.Rules;

// The texts of the signal files of a change, read once per run (case
// 0010 R-052, spec C-6): the reader of the repository, the base and the
// head of the change, and the paths the head holds.
//
// Every text is read once and kept: the text of a file at the base, so
// that the pairing and the comparisons read it no more than once, and
// the text of a file at the head, so that the every-rule check, the
// catalog and rule-kinds reads and the globalconfig comparison read it
// no more than once (#780, #801).
//
// A read that fails is not kept: the failure ends the run (R-011).
internal sealed class SignalTexts
{
    // The reader of the repository.
    private readonly IGitReader _git;

    // The revision the texts of the base are read at.
    private readonly string _baseSha;

    // The revision the texts of the head are read at.
    private readonly string _headSha;

    // The paths the head holds: a path that is gone at the head is not
    // read (#780).
    private readonly IReadOnlySet<string> _headPaths;

    // The texts read at the base, by path.
    private readonly Dictionary<string, string?> _baseTexts = [with(StringComparer.Ordinal)];

    // The texts read at the head, by path.
    private readonly Dictionary<string, string?> _headTexts = [with(StringComparer.Ordinal)];

    // The texts of the signal files of one change: the reader of the
    // repository, the two revisions of the change and the paths the head
    // holds.
    public SignalTexts(IGitReader git, string baseSha, string headSha, IReadOnlySet<string> headPaths)
    {
        ArgumentNullException.ThrowIfNull(git);
        ArgumentNullException.ThrowIfNull(headPaths);

        _git = git;
        _baseSha = baseSha;
        _headSha = headSha;
        _headPaths = headPaths;
    }

    // Whether the head holds the path: a path that is gone at the head
    // is not read (#780).
    public bool HeadHas(string path)
        => _headPaths.Contains(path);

    // The text of a file at one side of the change, the head or the base,
    // or null when that revision holds no such file.
    //
    // The text is read once and kept: the text already read at that
    // revision is returned without reading again.
    public async Task<string?> TextAsync(SignalSide side, string path, CancellationToken ct)
    {
        (string sha, Dictionary<string, string?> cache) = side switch
        {
            SignalSide.Head => (_headSha, _headTexts),
            SignalSide.Base => (_baseSha, _baseTexts),
            _ => throw new ArgumentOutOfRangeException(nameof(side), side, "no side for this signal text"),
        };

        if (cache.TryGetValue(path, out string? cached))
        {
            return cached;
        }

        string? text = await _git.ReadFileAtAsync(sha, path, ct).ConfigureAwait(false);
        cache[path] = text;
        return text;
    }
}
