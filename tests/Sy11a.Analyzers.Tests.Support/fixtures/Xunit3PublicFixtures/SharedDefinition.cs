using Xunit;

namespace Xunit3PublicFixtures;

[CollectionDefinition("shared")]
public sealed class SharedDefinition : ICollectionFixture<SharedState>;
