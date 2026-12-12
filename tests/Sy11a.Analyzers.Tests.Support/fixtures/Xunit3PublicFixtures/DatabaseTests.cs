using Xunit;

namespace Xunit3PublicFixtures;

public sealed class DatabaseTests(Database database) : IClassFixture<Database>
{
    [Fact]
    public void Database_HasAName() => Assert.NotEmpty(database.Name);
}
