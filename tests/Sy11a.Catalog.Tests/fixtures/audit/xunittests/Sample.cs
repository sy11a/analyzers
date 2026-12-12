using Xunit;

namespace AuditXunit;

public class Sample
{
    [Fact]
    public void Has_an_underscore_name()
    {
        Assert.True(true);
    }
}
