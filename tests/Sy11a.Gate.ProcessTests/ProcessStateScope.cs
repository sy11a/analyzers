namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// Saves the <c>PATH</c>, the named environment variables and the current directory of the test process, and puts them back
/// on dispose. For the tests of <see cref="ProcessStateGroup"/> only.
/// </summary>
internal sealed class ProcessStateScope : IDisposable
{
    private readonly string _currentDirectory = Directory.GetCurrentDirectory();

    private readonly Dictionary<string, string?> _variables;

    public ProcessStateScope(params string[] variables)
    {
        _variables = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["PATH"] = Environment.GetEnvironmentVariable("PATH"),
        };
        foreach (string variable in variables)
        {
            _variables[variable] = Environment.GetEnvironmentVariable(variable);
        }
    }

    public static void SetPath(params string[] entries)
        => Environment.SetEnvironmentVariable("PATH", string.Join(Path.PathSeparator, entries));

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_currentDirectory);
        foreach (KeyValuePair<string, string?> variable in _variables)
        {
            Environment.SetEnvironmentVariable(variable.Key, variable.Value);
        }
    }
}
