using Xunit;

namespace Tests;

public sealed class GreeterTests
{
    [Fact]
    public void Hello_IsNotEmpty() => Assert.NotEmpty(Greeter.Hello());
}
