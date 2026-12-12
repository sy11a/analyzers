namespace Sy11a.Lint.Tests;

/// <summary>
/// Sets process environment variables for the length of a test and puts the previous values back. The environment is
/// process-wide: the tests that use it run in a collection that is not parallelised.
/// </summary>
internal sealed class EnvironmentScope : IDisposable
{
    private readonly List<(string Name, string? Previous)> _previous = [];

    public EnvironmentScope(params (string Name, string? Value)[] variables)
    {
        foreach ((string name, string? value) in variables)
        {
            _previous.Add((name, Environment.GetEnvironmentVariable(name)));
            Environment.SetEnvironmentVariable(variable: name, value: value);
        }
    }

    public void Dispose()
    {
        foreach ((string name, string? previous) in _previous)
        {
            Environment.SetEnvironmentVariable(variable: name, value: previous);
        }
    }
}
