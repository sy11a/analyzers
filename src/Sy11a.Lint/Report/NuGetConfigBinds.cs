using System.Xml;
using System.Xml.Linq;

namespace Sy11a.Lint.Report;

// The NuGet paths the sandbox must keep visible (decision 0009): the restore
// and the build run under bwrap with a closed `--tmpfs /tmp`, so a
// NuGet.config, a local folder feed or a fallback folder that lies under /tmp
// (or anywhere else the sandbox hides) is invisible to them - the sandboxed
// restore silently loses sources and the policy package never reaches the
// build. The fix is to resolve the effective NuGet config chain on the host,
// before the sandbox starts, and bind every path it names read-only.
//
// What is collected: the config files `dotnet nuget config paths
// --working-directory <dir>` reports (run through the trusted dotnet, so a
// fake dotnet on PATH cannot forge the chain; a failing invocation throws
// TrustFailureException, which the caller turns into SY-SANDBOX), plus every
// local path those files name: the `value` attribute of every `add` element
// under `configuration/packageSources` and
// `configuration/fallbackPackageFolders`. A value counts as local when it is
// not an absolute URI with a scheme other than `file`; a relative local value
// is resolved against the config file's own directory (NuGet resolves feed
// paths the same way).
//
// What is skipped, and why:
//   - a config file that does not exist: nothing to bind, and NuGet itself
//     ignores a configured-but-absent file;
//   - the values of a config file that is not valid XML (the file path is
//     still kept - NuGet reports the parse error itself);
//   - remote values (`https://...` and every other non-file scheme): only
//     file-system paths need a bind;
//   - a value containing `%`: environment-variable syntax this tool does not
//     expand, so it names no host path;
//   - a local path that exists neither as a directory nor as a file: a
//     missing feed is NuGet's error to report, not a trusted root, and a
//     read-only bind of a missing path would fail the sandbox.
//
// The returned list keeps first-occurrence order and is deduplicated
// ordinally; the sandbox decision resolves it before any build runs and the
// sandbox builder binds each entry read-only.
internal static class NuGetConfigBinds
{
    public static async Task<IReadOnlyList<string>> ResolveAsync(string dotnetPath, string workingDirectory, CancellationToken cancellationToken)
    {
        string[] lines = await TrustRoots
            .RunDotnetAsync(workingDirectory, unsetEnv: null, dotnetPath, cancellationToken, "nuget", "config", "paths", "--working-directory", workingDirectory)
            .ConfigureAwait(false);

        List<string> paths = [];
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (string line in lines)
        {
            string configPath = line.Trim();
            if (configPath.Length is 0 || !File.Exists(configPath))
            {
                continue;
            }

            AddOnce(paths, seen, configPath);
            foreach (string value in ReadLocalValues(configPath))
            {
                AddOnce(paths, seen, ResolveAgainstConfigDirectory(configPath, value));
            }
        }

        return paths;
    }

    // The local source values of one existing config file: the `value`
    // attribute of every `add` element under configuration/packageSources and
    // configuration/fallbackPackageFolders, filtered by TryLocalPath. A file
    // that is not valid XML (or became unreadable between the existence check
    // and the read) yields no values; its path is already on the list and
    // NuGet reports the parse error itself.
    private static IEnumerable<string> ReadLocalValues(string configPath)
    {
        XmlReaderSettings settings = new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        };
        try
        {
            using XmlReader reader = XmlReader.Create(configPath, settings);
            XDocument document = XDocument.Load(reader);
            XElement? configuration = document.Element("configuration");
            return EnumerateLocalValues(configuration?.Element("packageSources"))
                .Concat(EnumerateLocalValues(configuration?.Element("fallbackPackageFolders")));
        }
        catch (XmlException) { return []; }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    private static IEnumerable<string> EnumerateLocalValues(XElement? container)
    {
        if (container is null)
        {
            yield break;
        }

        foreach (XElement add in container.Elements("add"))
        {
            string? value = add.Attribute("value")?.Value;
            if (!string.IsNullOrEmpty(value)
                && !value.Contains('%', StringComparison.Ordinal)
                && TryLocalPath(value, out string localPath))
            {
                yield return localPath;
            }
        }
    }

    // A value is local when it is not an absolute URI with a scheme other
    // than `file`: a file URI contributes its LocalPath, a relative string is
    // taken as a path as written, and every other absolute URI (https://,
    // ftp://, ...) is remote and skipped.
    private static bool TryLocalPath(string value, out string localPath)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out Uri? uri))
        {
            localPath = uri.IsFile ? uri.LocalPath : string.Empty;
            return uri.IsFile;
        }

        localPath = value;
        return true;
    }

    private static string ResolveAgainstConfigDirectory(string configPath, string localValue)
    {
        string directory = Path.GetDirectoryName(configPath) ?? string.Empty;
        return Path.GetFullPath(Path.Combine(directory, localValue));
    }

    // A local path is kept only when it exists: a missing feed is NuGet's
    // error to report, not a trusted root, and a missing read-only bind would
    // fail the sandbox. Dedup is ordinal, first occurrence wins (the shared
    // FirstWinsPaths helper).
    private static void AddOnce(List<string> paths, HashSet<string> seen, string path)
    {
        if (!Directory.Exists(path) && !File.Exists(path))
        {
            return;
        }

        _ = FirstWinsPaths.Add(path, seen, paths);
    }
}
