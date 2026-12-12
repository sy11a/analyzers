using System.CommandLine;

namespace Sy11a.Deps.Tests;

/// <summary>
/// One run of the command tree in this process, so that coverage sees the code: while the scope lives, the console is captured
/// and the current directory is the run's; <see cref="Configuration"/> hands the captured writers to the invocation, and
/// <see cref="Result"/> reads them after the run. Disposing the scope puts the console and the current directory back. Callers
/// belong to <see cref="InProcessGroup"/>.
/// </summary>
internal sealed class InProcessRun : IDisposable
{
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();
    private readonly Action _restore;

    public InProcessRun(string workingDirectory)
    {
        string previousDirectory = Directory.GetCurrentDirectory();
        TextWriter previousOut = Console.Out;
        TextWriter previousError = Console.Error;
        _restore = () =>
        {
            Console.SetOut(previousOut);
            Console.SetError(previousError);
            Directory.SetCurrentDirectory(previousDirectory);
        };
        try
        {
            Directory.SetCurrentDirectory(workingDirectory);
            Console.SetOut(_output);
            Console.SetError(_error);
        }
        catch (Exception)
        {
            Dispose();
            throw;
        }

        Configuration = new InvocationConfiguration
        {
            Output = _output,
            Error = _error,
            EnableDefaultExceptionHandler = false,
        };
    }

    /// <summary>
    /// The invocation settings of the run: the captured writers, and exceptions left to the test.
    /// </summary>
    public InvocationConfiguration Configuration { get; }

    /// <summary>
    /// The run's exit code with what it wrote so far.
    /// </summary>
    public DepsRun Result(int exitCode) => new(exitCode, _output.ToString(), _error.ToString());

    public void Dispose()
    {
        _restore();
        _output.Dispose();
        _error.Dispose();
    }
}
