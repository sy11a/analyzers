namespace Xunit3PublicTypesNotSuppressed;

internal sealed class Holder : IHolder<HeldType>
{
    public HeldType Value { get; } = new();
}
