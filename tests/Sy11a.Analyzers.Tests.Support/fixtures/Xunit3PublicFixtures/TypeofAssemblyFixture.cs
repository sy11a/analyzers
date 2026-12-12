using Xunit;

[assembly: AssemblyFixture(typeof(Xunit3PublicFixtures.TypeofAssemblyFixture))]

namespace Xunit3PublicFixtures;

public sealed class TypeofAssemblyFixture
{
    public string Name { get; } = "typeof";
}
