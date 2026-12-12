namespace Sy11a.Deps.Rules;

// The reading of one target framework moniker (case 0011 R-062):
// the channel it targets (`8.0`), or none when the moniker names a
// world whose lifecycle this gate does not date — `netstandardX.Y`
// and the .NET Framework — and whether the moniker is of the legal
// grammar at all: an unrecognised one is refused as SYV-TFM by the
// caller (review 1.4, item 3), never guessed a channel for (the
// gate fails closed). A record, because the reading is data with
// value equality.
internal sealed record TfmChannel(string? Channel, bool Recognised)
{
    // A moniker that targets no channel this gate dates: no
    // finding, and nothing to say.
    public static readonly TfmChannel None = new(Channel: null, Recognised: true);

    // A moniker outside the legal grammar: no channel, and the
    // caller's refusal naming it.
    public static readonly TfmChannel Unrecognised = new(Channel: null, Recognised: false);
}
