[assembly: CLSCompliant(false)]

namespace Xunit3PublicFixtures;

public sealed class SharedState
{
    public string Name { get; } = "shared";
}
