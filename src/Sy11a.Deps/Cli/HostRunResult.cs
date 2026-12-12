using System.Diagnostics.CodeAnalysis;
using Sy11a.Deps.Inputs;
using Sy11a.Deps.Mirror;
using Sy11a.Deps.Rules;

namespace Sy11a.Deps.Cli;

// The answer of one host run (case 0011 R-060, R-061): either the
// refusal — the gate error of the run (`GateErrors.Mirror` or
// `GateErrors.Host`) and the messages that name it — or everything a
// run that compared produced: the verdict, the platform it read and
// the catalog it read it against. The catalog rides along because
// `check`, which runs the same pipeline (R-061), needs it for the
// channels of its own rules; a refused run carries no half of a
// success. A record, because the answer is data with value equality.
internal sealed record HostRunResult(
    string? ErrorId,
    IReadOnlyList<string> Messages,
    HostVerdict? Verdict,
    PlatformListing? Platform,
    ReleaseCatalog? Catalog)
{
    // The refusal of a run that did not compare: the gate error and
    // its messages, one per problem, with no half of a success.
    public static HostRunResult Refusal(string errorId, IReadOnlyList<string> messages)
        => new(errorId, messages, Verdict: null, Platform: null, Catalog: null);

    // The answer of a run that compared: what it read and what it
    // found, with nothing to refuse.
    public static HostRunResult Success(HostVerdict verdict, PlatformListing platform, ReleaseCatalog catalog)
        => new(ErrorId: null, Messages: [], Verdict: verdict, Platform: platform, Catalog: catalog);

    // The mark of a refusal: a success carries no error. The commands
    // that read a result ask it first, so it carries the null-state of
    // the half they then read.
    [MemberNotNullWhen(true, nameof(ErrorId))]
    [MemberNotNullWhen(false, nameof(Verdict))]
    [MemberNotNullWhen(false, nameof(Platform))]
    [MemberNotNullWhen(false, nameof(Catalog))]
    public bool Refused => ErrorId is not null;
}
