namespace Sy11a.Docs.Tests;

/// <summary>
/// The full checks of fixture repositories that the check tests share.
/// </summary>
internal static class RepositoryChecks
{
    /// <summary>
    /// A repository with the regular files (<c>path=content</c>) tracked, the symbolic links (<c>path=target</c>) and the gitlinks set in
    /// the index only, and the settings file when its text is given, checked in full.
    /// </summary>
    public static async Task<CheckedRepository> CheckAsync(
        IEnumerable<string> files,
        IEnumerable<string>? links = null,
        string? settings = null,
        IEnumerable<string>? gitlinks = null)
    {
        using GitFixture fixture = await BuildAsync([.. files], [.. links ?? []], settings, [.. gitlinks ?? []]);
        return await CheckAsync(fixture);
    }

    /// <summary>
    /// The regular files for <see cref="CheckAsync(IEnumerable{string}, IEnumerable{string}?, string?, IEnumerable{string}?)"/>, each
    /// written as <c>path=content</c> where a content that ends in <c>*N</c> is expanded to its text followed by N bytes of generated text
    /// (<see cref="FixtureText.Expand"/>).
    /// </summary>
    public static string[] Expanded(IEnumerable<string> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        return [.. files.Select(entry => FixtureText.Expand(entry))];
    }

    /// <summary>
    /// The full check of a fixture repository as it stands.
    /// </summary>
    public static async Task<CheckedRepository> CheckAsync(GitFixture fixture)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);
        return new CheckedRepository(run, run.ReadSarif());
    }

    // The fixture repository of CheckAsync: disposed when building it fails, handed to the caller otherwise.
    private static async Task<GitFixture> BuildAsync(string[] files, string[] links, string? settings, string[] gitlinks)
    {
        GitFixture fixture = await GitFixture.CreateTrackingAsync(files);
        try
        {
            foreach (string[] link in links.Select(entry => entry.Split('=', 2)))
            {
                _ = await fixture.TrackAsAsync("120000", link[0], link[1]);
            }

            foreach (string gitlink in gitlinks)
            {
                // A submodule entry: any object id will do, git does not look for the commit.
                _ = await fixture.TrackAsAsync("160000", gitlink, "not a commit");
            }

            if (settings is not null)
            {
                await fixture.TrackAsync("sy11a-analyzers.json", settings);
            }
        }
        catch (Exception)
        {
            fixture.Dispose();
            throw;
        }

        return fixture;
    }
}
