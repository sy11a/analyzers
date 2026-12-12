using Xunit;

[assembly: AssemblyFixture<Xunit3PublicFixtures.GenericAssemblyFixture>]

namespace Xunit3PublicFixtures;

public sealed class GenericAssemblyFixture
{
    public string Name { get; } = "generic";
}
