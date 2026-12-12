using Xunit;

namespace Xunit3PublicFixtures;

public sealed class CacheTests(ValueCache<int> cache) : IClassFixture<ValueCache<int>>
{
    [Fact]
    public void Cache_StartsEmpty() => Assert.Empty(cache.Items);
}
