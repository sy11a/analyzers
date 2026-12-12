namespace Sy11a.Arch.Tests;

/// <summary>
/// Redirects the console of the test process to two writers while it lives. The console is process wide, so the tests that use it share one class.
/// </summary>
internal sealed class ConsoleCapture : IDisposable
{
    private readonly StringWriter _output = new();

    private readonly StringWriter _errors = new();

    private readonly Action _restore;

    public ConsoleCapture()
    {
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        _restore = () =>
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        };
        Console.SetOut(_output);
        Console.SetError(_errors);
    }

    public string Output => _output.ToString();

    public string Error => _errors.ToString();

    public void Dispose()
    {
        _restore();
        _output.Dispose();
        _errors.Dispose();
    }
}
