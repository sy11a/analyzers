using System.Runtime.Versioning;

namespace Sy11a.Lint.Tests;

/// <summary>
/// Fake `dotnet` executables without the "Text file busy" race. exec fails with ETXTBSY while any process still holds a write
/// handle to the file, and a child forked by a parallel test does for the moment between its fork and its exec. So no test
/// writes an executable: each install directory gets its launcher script when it is first used — before any child of that
/// directory starts, the directory belongs to one test alone — and it never changes afterwards. A fake is a symlink to it
/// plus a plain `body` file next to the symlink, which the launcher sources (nothing execs a file that was just written).
/// The launcher lives in the install directory itself, so a sandboxed run that binds the directory (#951) can exec the fake
/// whatever TMPDIR the host has.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal static class FakeDotnets
{
    /// <summary>
    /// A `dotnet` in <paramref name="directory"/> that runs <paramref name="body"/> as shell commands; inside the body the
    /// directory is `${0%/*}`. Installing again in the same directory replaces the body.
    /// </summary>
    public static string Install(string directory, string body)
    {
        _ = Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "dotnet");
        File.WriteAllText(Path.Combine(directory, "body"), body + "\n");
        string launcher = Path.Combine(directory, "launcher");
        if (!File.Exists(launcher))
        {
            File.WriteAllText(launcher, "#!/bin/sh\n. \"${0%/*}/body\"\n");
            File.SetUnixFileMode(launcher, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        if (!File.Exists(path))
        {
            _ = File.CreateSymbolicLink(path, launcher);
        }

        return path;
    }
}
