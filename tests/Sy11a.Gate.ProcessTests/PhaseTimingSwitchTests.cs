namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1368 C8: with no writer named, the phase lines go to the process's stderr only when SY11A_PHASE_TIMINGS is exactly "1".
/// The rows set that variable and the console's error writer, both process wide, so they run in the
/// <see cref="ProcessStateGroup"/> collection.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class PhaseTimingSwitchTests
{
    [Fact]
    public async Task SwitchUnset_WritesNothingAsync()
    {
        string error = await CaptureAsync(value: null);

        Assert.Empty(error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("true")]
    [InlineData(" 1")]
    [InlineData("1 ")]
    public async Task SwitchOtherThanOne_WritesNothingAsync(string value)
    {
        string error = await CaptureAsync(value);

        Assert.Empty(error);
    }

    [Fact]
    public async Task SwitchOne_WritesEachPhaseToStandardErrorAsync()
    {
        string error = await CaptureAsync("1");

        Assert.Equal(["sync", "async", "plain"], error.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(' ')[1]), StringComparer.Ordinal);
        Assert.All(error.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries), line => Assert.StartsWith("phase: ", line, StringComparison.Ordinal));
    }

    // A named writer gets the line whatever the switch says; the console gets nothing.
    [Fact]
    public async Task ANamedWriter_IsUsedWithTheSwitchUnsetAsync()
    {
        using ProcessStateScope state = new(PhaseTiming.SwitchVariable);
        Environment.SetEnvironmentVariable(PhaseTiming.SwitchVariable, value: null);
        await using StringWriter named = new();

        string console = await WithErrorAsync(async () => await PhaseTiming.TimeAsync("named", () => Task.FromResult(1), named));

        Assert.Empty(console);
        Assert.StartsWith("phase: named ", named.ToString(), StringComparison.Ordinal);
    }

    private static async Task<string> CaptureAsync(string? value)
    {
        using ProcessStateScope state = new(PhaseTiming.SwitchVariable);
        Environment.SetEnvironmentVariable(PhaseTiming.SwitchVariable, value);
        return await WithErrorAsync(async () =>
        {
            _ = PhaseTiming.Time("sync", () => 1);
            _ = await PhaseTiming.TimeAsync("async", () => Task.FromResult(2));
            await PhaseTiming.TimeAsync("plain", () => Task.CompletedTask);
            return 0;
        });
    }

    private static async Task<string> WithErrorAsync(Func<Task<int>> call)
    {
        TextWriter previous = Console.Error;
        await using StringWriter captured = new();
        Console.SetError(captured);
        try
        {
            _ = await call();
        }
        finally
        {
            Console.SetError(previous);
        }

        return captured.ToString();
    }
}
