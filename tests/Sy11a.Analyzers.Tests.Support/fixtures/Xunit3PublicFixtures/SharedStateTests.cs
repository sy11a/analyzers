using Xunit;

namespace Xunit3PublicFixtures;

[Collection("shared")]
public sealed class SharedStateTests(SharedState state)
{
    [Fact]
    public void State_HasAName() => Assert.NotEmpty(state.Name);
}
