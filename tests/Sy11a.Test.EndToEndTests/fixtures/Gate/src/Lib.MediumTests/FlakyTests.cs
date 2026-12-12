namespace Probe.MediumTests;

public sealed class FlakyTests
{
    private const string Marker = "";

    [Fact]
    public void Fails_on_the_first_execution_and_passes_on_the_second()
    {
        if (File.Exists(Marker))
        {
            return;
        }

        File.WriteAllText(Marker, "seen");
        Assert.Fail("first execution fails by design");
    }
}
