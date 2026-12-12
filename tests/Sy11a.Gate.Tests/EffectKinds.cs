namespace Sy11a.Gate.Tests;

/// <summary>
/// A kinds file with one entry per (kind, effect) pair the format allows. The effect tests of the gate and the profile
/// report tests of sy11a-lint classify with it; Sy11a.Lint.SmallTests links this file, it does not copy it.
/// </summary>
internal static class EffectKinds
{
    // The ids are in ordinal order, as RuleKinds.Parse requires.
    private const string Json = /*lang=json,strict*/ """
        [
          {"id":"CA1010","kind":"quality","effect":"warn","variant":null,"reason":"quality that warns"},
          {"id":"CA2100","kind":"quality","effect":"block","variant":null,"reason":"quality that blocks"},
          {"id":"IDE0008","kind":"consistency","effect":"warn","variant":"var-vs-explicit","reason":"house variant"}
        ]
        """;

    internal static RuleKinds Kinds { get; } = RuleKinds.Parse(Json);
}
