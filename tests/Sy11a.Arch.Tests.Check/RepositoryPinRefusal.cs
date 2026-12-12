using Sy11a.Arch.Cli;
using Sy11a.Gate;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The refusals of the repository pin (#1419), shared by the pin rows: a pin that could not be taken (the listing answers a
/// refusal with no path, the pin's Failure is SY-SANDBOX with the "cannot be pinned" words and that refusal neutralised, and
/// the pin refuses an Ok batch with that same Failure), and a check that found a pinned path changed (SY-SANDBOX naming it
/// in the repository or the workspace).
/// </summary>
internal static class RepositoryPinRefusal
{
    /// <summary>
    /// The words of a check that found a pinned path changed, before the path.
    /// </summary>
    public const string ChangedWords = "the sandboxed restore or workspace load changed ";

    private const string Prefix = "the repository cannot be pinned before the sandboxed load: ";

    /// <summary>
    /// Asserts the SY-SANDBOX refusal of a changed tree, naming <paramref name="path"/> (neutralised) as the first changed one
    /// in <paramref name="where"/> ("the repository", "the workspace"), with no outcome loaded; returns it.
    /// </summary>
    public static LoadOutcome.Failed AssertChangedIn(LoadBatchOutcome outcome, string path, string where)
    {
        LoadOutcome.Failed failure = Assert.IsType<LoadOutcome.Failed>(outcome.Failure);
        Assert.Equal(LoadOutcome.SandboxRuleId, failure.RuleId);
        Assert.Empty(outcome.Loaded);
        Assert.Contains(ChangedWords + ShownText.Neutralise(path) + " in " + where + "; ", failure.Reason, StringComparison.Ordinal);
        return failure;
    }

    /// <summary>
    /// Takes the pin of <paramref name="root"/> and lists it, asserts the refusal above with <paramref name="words"/> in it, and
    /// returns the pin's Failure.
    /// </summary>
    public static async Task<LoadOutcome.Failed> AssertNotPinnedAsync(string root, string words, CancellationToken cancellationToken)
    {
        RepositoryPin pin = await RepositoryPin.TakeAsync(root, cancellationToken);
        (IReadOnlyList<string> paths, string? refusal) = await RepositoryPinFiles.ListAsync(root, cancellationToken);

        Assert.Empty(paths);
        Assert.NotNull(refusal);
        Assert.Contains(words, refusal, StringComparison.Ordinal);
        LoadOutcome.Failed failure = Assert.IsType<LoadOutcome.Failed>(pin.Failure);
        Assert.Equal(LoadOutcome.SandboxRuleId, failure.RuleId);
        Assert.Equal(Prefix + ShownText.Neutralise(refusal), failure.Reason);
        LoadBatchOutcome refused = pin.Check(new LoadBatchOutcome(Failure: null, Loaded: []), cancellationToken);
        Assert.Same(failure, refused.Failure);
        Assert.Empty(refused.Loaded);
        return failure;
    }
}
