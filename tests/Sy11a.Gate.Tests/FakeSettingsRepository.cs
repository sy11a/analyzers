using Sy11a.Gate.Settings;

namespace Sy11a.Gate.Tests;

// A repository view in memory: the text of the settings file, the paths the repository holds, and optionally a failure.
internal sealed class FakeSettingsRepository : ISettingsRepository
{
    private readonly string? _file;
    private readonly HashSet<string> _paths;
    private readonly Exception? _failure;
    private readonly Exception? _existsFailure;

    public FakeSettingsRepository(string? file, IEnumerable<string>? paths = null, Exception? failure = null, Exception? existsFailure = null)
    {
        _existsFailure = existsFailure;
        _file = file;
        _paths = new HashSet<string>(paths ?? [], StringComparer.Ordinal);
        _failure = failure;
    }

    public string? ReadSettingsFile()
    {
        if (_failure is not null)
        {
            throw _failure;
        }

        return _file;
    }

    public bool Exists(string repositoryPath)
    {
        if (_existsFailure is not null)
        {
            throw _existsFailure;
        }

        return _paths.Contains(repositoryPath);
    }
}
