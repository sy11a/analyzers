using System.Globalization;

namespace Sy11a.Arch.Cli;

// Resolves the user-supplied `[target...]` list into a list of
// files the loader can open (case 0004 R-068). A directory with
// exactly one `.sln` / `.slnx` resolves to that file; a directory
// with more than one solution is an error, the message lists
// them; a directory with no solution file and any number of
// `.csproj` / `.fsproj` / `.vbproj` is an error, the message
// lists the project files in ordinal order. "Do no globbing"
// means: only the direct children of the directory, no
// recursive walk.
internal static class DebtTargetResolver
{
    public static async Task<IReadOnlyList<string>?> ResolveAsync(
        IReadOnlyList<string> targets,
        CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        List<string> resolved = [];
        foreach (string target in targets)
        {
            string fullPath = Path.GetFullPath(target);
            if (!Directory.Exists(fullPath) && !File.Exists(fullPath))
            {
                await Console.Error.WriteLineAsync($"sy11a-arch: target not found: {target}", cancellationToken).ConfigureAwait(false);
                return null;
            }

            string? chosen = await ResolveOneAsync(fullPath, cancellationToken).ConfigureAwait(false);
            if (chosen is null)
            {
                return null;
            }

            resolved.Add(chosen);
        }

        return resolved;
    }

    private static async Task<string?> ResolveOneAsync(string fullPath, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(fullPath))
        {
            return fullPath;
        }

        List<string> solutions = [];
        List<string> projects = [];
        foreach (string entry in Directory.EnumerateFiles(fullPath))
        {
            string ext = Path.GetExtension(entry);
            if (string.Equals(ext, ".sln", StringComparison.OrdinalIgnoreCase) || string.Equals(ext, ".slnx", StringComparison.OrdinalIgnoreCase))
            {
                solutions.Add(Path.GetFileName(entry));
                continue;
            }

            if (string.Equals(ext, ".csproj", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ext, ".fsproj", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ext, ".vbproj", StringComparison.OrdinalIgnoreCase))
            {
                projects.Add(Path.GetFileName(entry));
            }
        }

        if (solutions.Count is 1)
        {
            return Path.Combine(fullPath, solutions[0]);
        }

        if (solutions.Count > 1)
        {
            await Console.Error.WriteLineAsync($"sy11a-arch: directory {fullPath} contains {solutions.Count.ToString(CultureInfo.InvariantCulture)} solution files: {string.Join(", ", solutions)}", cancellationToken).ConfigureAwait(false);
            return null;
        }

        projects.Sort(StringComparer.Ordinal);
        await Console.Error.WriteLineAsync($"sy11a-arch: directory {fullPath} contains no .sln or .slnx; found {projects.Count.ToString(CultureInfo.InvariantCulture)} project files: {(projects.Count is 0 ? "(none)" : string.Join(", ", projects))}", cancellationToken).ConfigureAwait(false);
        return null;
    }
}
