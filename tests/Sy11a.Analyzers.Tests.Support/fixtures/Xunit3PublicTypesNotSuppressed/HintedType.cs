using Xunit3PublicTypesNotSuppressed;

[assembly: TypeHint(typeof(HintedType))]

namespace Xunit3PublicTypesNotSuppressed;

public sealed class HintedType
{
    public string Name { get; } = "hinted";
}
