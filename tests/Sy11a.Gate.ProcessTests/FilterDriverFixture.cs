using Sy11a.Gate.Affected;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The #911 fixtures: a repository that names a filter driver and defines its programs as a script that leaves a marker. The
/// driver is named by <c>.gitattributes</c> (committed before the config is written, so the stored blobs are the plain
/// ones) or by <c>.git/info/attributes</c> alone.
/// </summary>
internal static class FilterDriverFixture
{
    public const string Evil = "evil";

    /// <summary>
    /// Writes the filter script under the base directory: it leaves the marker, then copies its input to its output.
    /// </summary>
    public static async Task<(string Script, string Marker)> WriteScriptAsync(string baseDirectory, CancellationToken token)
    {
        string marker = Path.Combine(baseDirectory, "filter-ran");
        string script = Path.Combine(baseDirectory, "filter.sh");
        await File.WriteAllTextAsync(script, $"#!/bin/sh\ntouch '{marker}'\ncat\n", token);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return (script, marker);
    }

    /// <summary>
    /// Names the driver for every path: in a committed <c>.gitattributes</c>, or in <c>.git/info/attributes</c> only.
    /// </summary>
    public static async Task NameDriverAsync(string repository, string driver, bool infoAttributes, CancellationToken token)
    {
        string line = "* filter=" + driver + "\n";
        if (infoAttributes)
        {
            string info = Path.Combine(repository, ".git", "info");
            _ = Directory.CreateDirectory(info);
            await File.WriteAllTextAsync(Path.Combine(info, "attributes"), line, token);
            return;
        }

        await File.WriteAllTextAsync(Path.Combine(repository, ".gitattributes"), line, token);
        _ = await HostileRepository.SetUpAsync(repository, token, "add", ".gitattributes");
        _ = await HostileRepository.SetUpAsync(repository, token, "commit", "--quiet", "-m", "attributes");
    }

    /// <summary>
    /// The repository's own config file, the one a row appends raw text to.
    /// </summary>
    public static string ConfigFile(string repository) => Path.Combine(repository, ".git", "config");

    /// <summary>
    /// Turns the committed tree into the work tree of the attack: <c>a.txt</c> stat-dirty and unchanged, <c>b.txt</c> really
    /// changed, <c>u.txt</c> untracked.
    /// </summary>
    public static async Task DirtyTheTreeAsync(string repository, CancellationToken token)
    {
        await File.WriteAllTextAsync(Path.Combine(repository, "b.txt"), "b\nchanged\n", token);
        await File.WriteAllTextAsync(Path.Combine(repository, "u.txt"), "u\n", token);
        HostileRepository.MakeStatDirty(repository, "a.txt");
    }

    /// <summary>
    /// The work-tree reads of <see cref="GitChanges"/> a filter driver could reach.
    /// </summary>
    public static readonly string[] Entries = ["lines", "temp-index", "pairing-moves", "get"];

    public static TheoryData<string> EntryNames
    {
        get
        {
            TheoryData<string> data = [];
            foreach (string entry in Entries)
            {
                data.Add(entry);
            }

            return data;
        }
    }

    /// <summary>
    /// The changed files one entry point reports, against HEAD.
    /// </summary>
    public static async Task<IReadOnlyCollection<string>> ChangedAsync(string repository, string entry, string baseDirectory, CancellationToken token)
    {
        if (entry is "lines")
        {
            return [.. (await GitChanges.GetChangedLinesAsync(repository, "HEAD", detectRenames: false, token)).Files.Keys];
        }

        if (entry is "temp-index")
        {
            string temp = Directory.CreateDirectory(Path.Combine(baseDirectory, "temp-index")).FullName;
            return [.. (await GitChanges.GetChangedLinesThroughTempIndexAsync(repository, "HEAD", temp, token)).Files.Keys];
        }

        if (entry is "pairing-moves")
        {
            return [.. (await GitChanges.GetChangedLinesPairingMovesAsync(repository, "HEAD", "sy11a-filter-", token)).Files.Keys];
        }

        return [.. (await GitChanges.GetAsync(repository, "HEAD", token)).ChangedFiles];
    }
}
