namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1481: a probe of a child's fd 0 for the fake executables (shell scripts) the stdin rows start. <see cref="Script"/> is the
/// shell lines the fake runs: it records the link of its fd 0 and the exit code of a one-byte read bounded by <c>timeout 5</c>
/// (so no row hangs on an open stdin) into files of <c>directory</c>. <see cref="AssertEmptyPipeOfItsOwnAsync"/> checks them
/// afterwards: fd 0 was a pipe, not the test host's own stdin, and the read ended at once with no byte. A child that kept the
/// host's fd 0 fails the pipe check (a terminal, /dev/null) or the comparison (an inherited pipe); a pipe the parent left open
/// fails the read (exit 124). Shared by the Gate's process rows and linked into Sy11a.Arch.SmallTests (the jscpd start).
/// </summary>
internal sealed class StandardInputProbe
{
    private readonly string _linkFile;
    private readonly string _readFile;
    private readonly string _exitFile;
    private readonly string? _hostLink = new FileInfo("/proc/self/fd/0").LinkTarget;

    public StandardInputProbe(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (directory.Contains('\'', StringComparison.Ordinal))
        {
            throw new ArgumentException("the probe's directory is quoted in the script and must hold no single quote", nameof(directory));
        }

        _linkFile = Path.Combine(directory, "stdin-link");
        _readFile = Path.Combine(directory, "stdin-read");
        _exitFile = Path.Combine(directory, "stdin-exit");
    }

    public string Script
    {
        get
        {
            return "readlink /proc/self/fd/0 > '" + _linkFile + "'\n"
                + "timeout 5 head -c1 > '" + _readFile + "'\n"
                + "echo $? > '" + _exitFile + "'\n";
        }
    }

    public async Task AssertEmptyPipeOfItsOwnAsync(CancellationToken cancellationToken)
    {
        Assert.True(File.Exists(_exitFile), "the fd 0 probe did not run to its end in the child");
        string link = (await File.ReadAllTextAsync(_linkFile, cancellationToken)).TrimEnd('\n');
        string exit = (await File.ReadAllTextAsync(_exitFile, cancellationToken)).TrimEnd('\n');

        Assert.StartsWith("pipe:[", link, StringComparison.Ordinal);
        Assert.NotEqual(_hostLink, link, StringComparer.Ordinal);
        Assert.Equal("0", exit, StringComparer.Ordinal);
        Assert.Equal(0, new FileInfo(_readFile).Length);
    }
}
