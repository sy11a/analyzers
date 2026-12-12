using Xunit;

namespace Xunit3PublicFixtures;

public sealed class GenericAssemblyFixtureTests(GenericAssemblyFixture fixture)
{
    [Fact]
    public void Fixture_HasAName() => Assert.NotEmpty(fixture.Name);
}
