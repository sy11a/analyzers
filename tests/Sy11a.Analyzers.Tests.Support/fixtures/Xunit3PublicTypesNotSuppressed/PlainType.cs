[assembly: CLSCompliant(false)]

namespace Xunit3PublicTypesNotSuppressed;

public sealed class PlainType
{
    public string Name { get; } = new Holder().Value.Name;
}
