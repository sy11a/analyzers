namespace Sy11a.Test.Tests;

// Console.Error redirected to a string while the scope lives; disposing it puts the original writer back. Callers sit in
// the "Console" collection, like the callers of StderrCapture.
internal sealed class StderrScope : IDisposable
{
    private readonly StringWriter _captured = new();
    private readonly Action _restore;

    public StderrScope()
    {
        TextWriter original = Console.Error;
        _restore = () => Console.SetError(original);
        Console.SetError(_captured);
    }

    public string Stderr => _captured.ToString();

    public void Dispose()
    {
        _restore();
        _captured.Dispose();
    }
}
