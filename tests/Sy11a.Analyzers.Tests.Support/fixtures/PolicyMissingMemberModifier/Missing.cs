using System;

[assembly: CLSCompliant(false)]

namespace PolicyMissingMemberModifier;

public sealed class Missing
{
    int Value { get; }

    public int Reveal() => Value;
}
