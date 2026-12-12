using System.Text;

namespace Sy11a.Catalog.Tests;

/// <summary>
/// The process-wide state of a row that runs the corpus fetch through a stand-in <c>git</c>: the stand-in is written into a
/// directory put in front of <c>PATH</c>, a row may set other environment words of its own, and the ownership seam (#1042)
/// answers the stand-in as root-owned. <c>PATH</c> and the words named are saved when the row starts;
/// <see cref="Dispose"/> puts them back and resets the seam. Unix only: the stand-in is a shell script.
/// </summary>
internal sealed class StandInGit : IDisposable
{
    private const string PathName = "PATH";

    private readonly Dictionary<string, string?> _saved = [with(StringComparer.Ordinal)];

    internal StandInGit(params string[] names)
    {
        foreach (string name in (string[])[PathName, .. names])
        {
            _saved[name] = Environment.GetEnvironmentVariable(name);
        }
    }

    // Writes the stand-in script as bin/git, created executable (no window in which it exists without its mode), and puts
    // bin in front of the saved PATH; returns its path.
    internal async Task<string> InstallAsync(string bin, string script, CancellationToken cancellationToken)
    {
        string git = Path.Combine(bin, "git");
        FileStreamOptions options = new() { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        }

        await using (FileStream stream = new(git, options))
        {
            await stream.WriteAsync(Encoding.UTF8.GetBytes(script), cancellationToken);
        }

        Environment.SetEnvironmentVariable(PathName, bin + Path.PathSeparator + _saved[PathName]);
        return git;
    }

    public void Dispose()
    {
        OwnershipReadSeam.Reset();
        foreach (KeyValuePair<string, string?> saved in _saved)
        {
            Environment.SetEnvironmentVariable(saved.Key, saved.Value);
        }
    }
}
