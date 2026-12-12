namespace Sy11a.Lint.Tests;

/// <summary>
/// Plants one word of every family of the interpreter class (the loader's, the shell's, node's, OpenSSL's and the .NET
/// runtime's) in this process's environment and puts the old values back on dispose, so a row can prove that a child of
/// the gate does not inherit them (#1042). The classes that use it are in the serial collection
/// <see cref="GateEnvironmentTests.SerialName"/>, so the plant reaches no other test's children, and the children of these rows are fake
/// shell scripts, which the words do not touch.
/// </summary>
internal sealed class InterpreterClassProbe : IDisposable
{
    public static readonly string[] Names =
    [
        "LD_PRELOAD_PROBE",
        "LD_LIBRARY_PATH",
        "DYLD_INSERT_LIBRARIES",
        "BASH_ENV",
        "ENV",
        "NODE_OPTIONS",
        "NODE_PATH",
        "CORECLR_ENABLE_PROFILING",
        "CORECLR_PROFILER",
        "CORECLR_PROFILER_PATH_64",
        "DOTNET_ENABLE_PROFILING",
        "DOTNET_PROFILER",
        "DOTNET_PROFILER_PATH",
        "DOTNET_GCPath",
        "DOTNET_STARTUP_HOOKS",
        "OPENSSL_CONF",
    ];

    private readonly Dictionary<string, string?> _before = [with(global::System.StringComparer.Ordinal)];

    public InterpreterClassProbe()
    {
        foreach (string name in Names)
        {
            _before[name] = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(variable: name, value: "/elsewhere/planted");
        }
    }

    /// <summary>
    /// The names, of <see cref="Names"/>, that a child environment still holds.
    /// </summary>
    public static string[] Leaked(IEnumerable<string> childVariableNames)
    {
        HashSet<string> seen = new(childVariableNames, StringComparer.Ordinal);
        return [.. Names.Where(name => seen.Contains(name))];
    }

    public void Dispose()
    {
        foreach ((string name, string? value) in _before)
        {
            Environment.SetEnvironmentVariable(variable: name, value: value);
        }
    }
}
