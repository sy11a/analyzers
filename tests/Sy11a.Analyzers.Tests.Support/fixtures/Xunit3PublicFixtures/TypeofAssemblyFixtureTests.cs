using Xunit;

namespace Xunit3PublicFixtures;

public sealed class TypeofAssemblyFixtureTests(TypeofAssemblyFixture fixture)
{
    [Fact]
    public void Fixture_HasAName() => Assert.NotEmpty(fixture.Name);
}
