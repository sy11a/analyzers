namespace Sy11a.Gate.Tests;

/// <summary>
/// Runs a call with standard output and standard error redirected to strings; disposing the redirect puts the original writers back.
/// </summary>
internal sealed class ConsoleRedirect : IDisposable
{
    // The writers to put back; borrowed from the console, so this redirect never disposes them.
    private readonly (TextWriter Out, TextWriter Error) _previous = (Console.Out, Console.Error);

    private readonly StringWriter _capturedOut = new();

    private readonly StringWriter _capturedError = new();

    private ConsoleRedirect()
    {
        Console.SetOut(_capturedOut);
        Console.SetError(_capturedError);
    }

    // A synchronous call is handed in as `() => Task.FromResult(call())`.
    public static async Task<ConsoleRun> RunAsync(Func<Task<int>> call)
    {
        using ConsoleRedirect redirect = new();
        int exitCode = await call();
        return new ConsoleRun(exitCode, redirect._capturedOut.ToString(), redirect._capturedError.ToString());
    }

    public void Dispose()
    {
        Console.SetOut(_previous.Out);
        Console.SetError(_previous.Error);
        _capturedOut.Dispose();
        _capturedError.Dispose();
    }
}
