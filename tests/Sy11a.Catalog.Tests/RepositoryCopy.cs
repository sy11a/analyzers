using System.Diagnostics;

namespace Sy11a.Catalog.Tests;

// A private copy of the source tree for the end-to-end runs. The generator's probe builds
// projects of the tree it runs in; on the real tree it would share bin/obj with every other
// test project that builds the same projects in parallel (#253).
internal static class RepositoryCopy
{
    private static readonly string[] _skippedDirectories = [".git", ".github", ".lean-worker", "artifacts", "bin", "docs", "obj"];

    internal static void Create(string source, string target)
    {
        Copy(new DirectoryInfo(source), new DirectoryInfo(target));
        // The copy is its own git root, so `git rev-parse --show-toplevel` stops here even
        // when the temp directory sits inside another repository.
        using Process git = Process.Start(new ProcessStartInfo("git", ["init", "-q", target]) { UseShellExecute = false })!;
        git.WaitForExit();
        Assert.Equal(0, git.ExitCode);
    }

    private static void Copy(DirectoryInfo source, DirectoryInfo target)
    {
        _ = Directory.CreateDirectory(target.FullName);
        foreach (FileInfo file in source.GetFiles())
        {
            // A linked worktree has `.git` as a file that points back at the original repository.
            if (file.Name is not ".git")
            {
                _ = file.CopyTo(Path.Combine(target.FullName, file.Name));
            }
        }
        foreach (DirectoryInfo directory in source.GetDirectories())
        {
            if (!_skippedDirectories.Contains(directory.Name, StringComparer.Ordinal))
            {
                Copy(directory, new DirectoryInfo(Path.Combine(target.FullName, directory.Name)));
            }
        }
    }
}
