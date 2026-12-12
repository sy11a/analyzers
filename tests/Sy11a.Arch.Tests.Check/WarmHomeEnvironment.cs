using System.Runtime.Versioning;
using Sy11a.Gate.GitProcess;
using static Sy11a.Arch.Tests.OfflineConsumer;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The process environment of an in-process row that runs the tool's restore or load: a temporary directory with a warm
/// <c>HOME</c> (<c>home</c>) and an <c>XDG_CACHE_HOME</c> (<c>cache</c>), and a <c>TMPDIR</c> under /tmp - beside a test-owned
/// <c>HOME</c> the gate admits no other temp directory (#1422), and a folder under the <c>HOME</c> would show in the rows that
/// compare the home's tree. <c>HOME</c>, <c>XDG_CACHE_HOME</c>, <c>TMPDIR</c>, <c>PATH</c> and the extra variables are saved
/// first and put back on dispose, then both directories are removed. The variables are process wide: the rows run in the
/// non-parallel environment collection.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class WarmHomeEnvironment : IDisposable
{
    private readonly Dictionary<string, string?> _saved;

    private readonly TempDirectory _systemTemp;

    public WarmHomeEnvironment(params string[] extraVariables)
    {
        string[] variables = ["HOME", "XDG_CACHE_HOME", "TMPDIR", "PATH", .. extraVariables];
        _saved = variables.ToDictionary(v => v, v => Environment.GetEnvironmentVariable(v), StringComparer.Ordinal);
        _systemTemp = TempDirectory.UnderSystemTemp();
        Home = WarmHome(Directory.CreateDirectory(Temp.Combine("home")).FullName, DotnetHost.Resolve());
        Cache = Directory.CreateDirectory(Temp.Combine("cache")).FullName;
        Environment.SetEnvironmentVariable("HOME", Home);
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", Cache);
        Environment.SetEnvironmentVariable("TMPDIR", Tmp);
    }

    public TempDirectory Temp { get; } = new();

    public string Home { get; }

    public string Cache { get; }

    public string Tmp => _systemTemp.Path;

    public void Dispose()
    {
        foreach ((string name, string? value) in _saved)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        _systemTemp.Dispose();
        Temp.Dispose();
    }
}
