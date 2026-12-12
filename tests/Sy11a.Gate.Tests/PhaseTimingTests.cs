using System.Globalization;
using System.Text.RegularExpressions;

namespace Sy11a.Gate.Tests;

/// <summary>
/// #1368 C8: the `phase: &lt;name&gt; &lt;seconds&gt;s` lines, written to a named writer (the switch rows, which read the process
/// environment and the console, are in Sy11a.Gate.ProcessTests).
/// </summary>
public sealed class PhaseTimingTests
{
    [Fact]
    public void Line_HasTheNameAndTheSecondsWithTwoDecimalsInTheInvariantCulture()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            Assert.Equal("phase: x 1.23s", PhaseTiming.Line("x", TimeSpan.FromMilliseconds(1234)));
            Assert.Equal("phase: restore 0.00s", PhaseTiming.Line("restore", TimeSpan.Zero));
            Assert.Equal("phase: build 1234.50s", PhaseTiming.Line("build", TimeSpan.FromSeconds(1234.5)));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Time_WritesOneLineAndReturnsTheResult()
    {
        using StringWriter error = new();

        int result = PhaseTiming.Time("rules", () => 42, error);

        Assert.Equal(42, result);
        AssertOneLine(error, "rules");
    }

    [Fact]
    public async Task TimeAsync_WritesOneLineAndReturnsTheResultAsync()
    {
        await using StringWriter error = new();

        string result = await PhaseTiming.TimeAsync("graph", () => Task.FromResult("done"), error);

        Assert.Equal("done", result);
        AssertOneLine(error, "graph");
    }

    [Fact]
    public async Task TimeAsync_WithoutAResult_WritesOneLineAsync()
    {
        await using StringWriter error = new();
        bool ran = false;

        await PhaseTiming.TimeAsync(
            "verify",
            () =>
            {
                ran = true;
                return Task.CompletedTask;
            },
            error);

        Assert.True(ran);
        AssertOneLine(error, "verify");
    }

    // A failing run still shows where its time went: the line is written in the finally, and the exception is the work's own
    // (a throw in a synchronous phase, a throw or a faulted task in an asynchronous one, a canceled task).
    [Fact]
    public void ASynchronousPhaseThatThrows_StillWritesItsLine()
    {
        using StringWriter error = new();

        _ = Assert.Throws<InvalidOperationException>(() => PhaseTiming.Time<int>("rules", () => throw new InvalidOperationException("boom"), error));

        AssertOneLine(error, "rules");
    }

    [Theory]
    [InlineData("async throw")]
    [InlineData("faulted task")]
    [InlineData("canceled task")]
    public async Task APhaseWhoseWorkFails_StillWritesItsLineAsync(string failure)
    {
        await using StringWriter error = new();
        using CancellationTokenSource canceled = new();
        await canceled.CancelAsync();

        Exception thrown = await Assert.ThrowsAnyAsync<Exception>(failure switch
        {
            "async throw" => async () => await PhaseTiming.TimeAsync<int>("trust", () => throw new InvalidOperationException("boom"), error),
            "faulted task" => async () => await PhaseTiming.TimeAsync("trust", () => Task.FromException(new InvalidOperationException("boom")), error),
            _ => async () => await PhaseTiming.TimeAsync("trust", () => Task.FromCanceled<int>(canceled.Token), error),
        });

        Assert.True(thrown is InvalidOperationException { Message: "boom" } or OperationCanceledException, thrown.ToString());
        AssertOneLine(error, "trust");
    }

    // Phases nest (the lint's analysis holds its verifies): the inner line comes first, each phase writes its own.
    [Fact]
    public void NestedPhases_WriteOneLineEachInnerFirst()
    {
        using StringWriter error = new();

        _ = PhaseTiming.Time("analysis", () => PhaseTiming.Time("verify", () => 1, error), error);

        string[] lines = Lines(error);
        Assert.Equal(2, lines.Length);
        Assert.Matches(LinePattern("verify"), lines[0]);
        Assert.Matches(LinePattern("analysis"), lines[1]);
    }

    // A line that cannot be written is dropped: the timing never changes the run.
    [Fact]
    public async Task ADisposedWriter_DoesNotThrowAndTheResultStandsAsync()
    {
        StringWriter disposed = new();
        await disposed.DisposeAsync();

        await AssertEveryKindOfPhaseRunsAsync(disposed);
    }

    [Fact]
    public async Task AWriterThatFailsWithAnIoError_DoesNotThrowAsync()
    {
        await using BrokenWriter broken = new();

        await AssertEveryKindOfPhaseRunsAsync(broken);

        Assert.Equal(3, broken.Attempts);
    }

    private static async Task AssertEveryKindOfPhaseRunsAsync(TextWriter writer)
    {
        Assert.Equal(1, PhaseTiming.Time("rules", () => 1, writer));
        Assert.Equal(2, await PhaseTiming.TimeAsync("graph", () => Task.FromResult(2), writer));
        await PhaseTiming.TimeAsync("verify", () => Task.CompletedTask, writer);
    }

    // The work's own exception wins over a writer that fails too.
    [Fact]
    public void ADisposedWriter_KeepsTheWorksException()
    {
        StringWriter disposed = new();
        disposed.Dispose();

        _ = Assert.Throws<InvalidOperationException>(() => PhaseTiming.Time<int>("trust", () => throw new InvalidOperationException("boom"), disposed));
    }

    [Fact]
    public async Task NoWork_IsAnArgumentErrorAsync()
    {
        await using StringWriter error = new();

        _ = Assert.Throws<ArgumentNullException>(() => PhaseTiming.Time<int>("x", null!, error));
        _ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await PhaseTiming.TimeAsync<int>("x", null!, error));
        _ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await PhaseTiming.TimeAsync("x", null!, error));
        Assert.Empty(error.ToString());
    }

    private static string[] Lines(StringWriter error)
        => error.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    private static void AssertOneLine(StringWriter error, string phase)
        => Assert.Matches(LinePattern(phase), Assert.Single(Lines(error)));

    private static Regex LinePattern(string phase)
        => new($"^phase: {Regex.Escape(phase)} [0-9]+\\.[0-9]{{2}}s$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    // A writer whose every write fails as a closed stderr does.
    private sealed class BrokenWriter : TextWriter
    {
        public int Attempts { get; private set; }

        public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;

        public override void WriteLine(string? value)
        {
            Attempts++;
            throw new IOException("broken pipe");
        }

        public override Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            Attempts++;
            throw new IOException("broken pipe");
        }
    }
}
