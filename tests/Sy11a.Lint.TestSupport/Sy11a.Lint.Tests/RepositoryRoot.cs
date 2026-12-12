namespace Sy11a.Lint.Tests;

// Linked into the other test projects that read the repository: they never reference Sy11a.Lint.Tests.
public static class RepositoryRoot
{
    /// <summary>
    /// The nearest directory at or above the test host's directory that holds <c>Sy11a.Analyzers.slnx</c>.
    /// </summary>
    public static string Find()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Sy11a.Analyzers.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Sy11a.Analyzers.slnx not found above " + AppContext.BaseDirectory);
    }
}
