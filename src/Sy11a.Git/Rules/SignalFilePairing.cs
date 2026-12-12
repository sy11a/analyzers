using Sy11a.Git.Inputs;

namespace Sy11a.Git.Rules;

// The pairing of the signal files of a change (case 0010 R-052, spec
// C-6): the path a file has at the base and the path it has at the head.
//
// The pairing reads the repository, unlike the comparisons of the
// signals: a head path the base holds under another name is paired with
// it, and a file the change drops is read as one file (#764, R-052).
internal static class SignalFilePairing
{
    // The files the rule checks, as pairs of paths: the path a file has
    // at the base and the path it has at the head. A head path that is
    // missing at the base is paired first with the one unconsumed deleted
    // base-only path of the same kind. When there is no such candidate,
    // it is paired with the one deleted path that has the same file name.
    // The paired base-only path is consumed, so a pure rename is read as
    // one file (#764, R-052).
    //
    // Two candidates at the first step are told apart by the file name:
    // the one candidate that has the file name of the head path is the
    // base. Two candidates at the second step leave the base unknown.
    // The base-only paths that are not paired are checked on their own,
    // so the rule fails closed and nothing fails open (#757, #764,
    // R-052).
    internal static async Task<IReadOnlyList<SignalFile>> CheckedFilesAsync(
        SignalTexts texts,
        IReadOnlyList<string> headPaths,
        IReadOnlyList<string> basePaths,
        IReadOnlyList<ChangedPath> changed,
        CancellationToken ct)
    {
        HashSet<string> changedPaths = [with(StringComparer.Ordinal)];
        HashSet<string> deletedPaths = [with(StringComparer.Ordinal)];
        foreach (ChangedPath change in changed)
        {
            changedPaths.Add(change.Path);
            if (change.Status == 'D')
            {
                deletedPaths.Add(change.Path);
            }
        }

        List<string> baseOnly = GateSignals.Missing(basePaths, headPaths);
        HashSet<string> consumed = [with(StringComparer.Ordinal)];
        List<SignalFile> files = [];
        foreach (string headPath in headPaths)
        {
            if (!changedPaths.Contains(headPath))
            {
                continue;
            }

            SignalFile file = await PairAsync(
                texts,
                headPath,
                baseOnly,
                deletedPaths,
                consumed,
                ct).ConfigureAwait(false);
            files.Add(file);
            if (file.BasePath is { } basePath)
            {
                consumed.Add(basePath);
            }
        }

        foreach (string basePath in baseOnly)
        {
            if (!consumed.Contains(basePath) && changedPaths.Contains(basePath))
            {
                files.Add(new SignalFile(basePath, basePath));
            }
        }

        return files;
    }

    // The problem of a path the settings name that is not a file at the
    // head: the catalog, the globalconfigs and the rule-kinds file the
    // rule reads must be files the head holds, or the change must delete
    // them. A path that is not there is a problem of the run (exit 2): the
    // gate reads the signals of a stricter gate from those files, and a
    // file it cannot read must not pass as a gate with no signals (R-011,
    // R-052).
    //
    // The files of the head are the ones the check is about: a file of the
    // base that the head does not name may well be gone at the head, and
    // that is no problem of the run (R-011, #764).
    internal static string? SettingsProblem(
        SignalFiles files,
        IReadOnlyList<ChangedPath> changed,
        SignalTexts texts)
    {
        HashSet<string> deleted = new(
            changed.Where(static path => path.Status == 'D').Select(static path => path.Path),
            StringComparer.Ordinal);

        foreach (string path in files.Catalogs.Concat(files.GlobalConfigs).Concat(files.RuleKinds))
        {
            if (!texts.HeadHas(path) && !deleted.Contains(path))
            {
                return MissingSettingsPath(path);
            }
        }

        return null;
    }

    // The pair of a head path that the change touches. The base-only
    // candidate comes first: the one unconsumed deleted base-only path
    // of the same kind is the base. The same-name deleted path is the
    // fallback when there is no such candidate (#764, R-052).
    //
    // Two candidates at the first step are told apart by the file name:
    // the one candidate that has the file name of the head path is the
    // base. Two candidates at the second step, and two candidates of the
    // same file name at either step, leave the base unknown (#757, R-052).
    private static async Task<SignalFile> PairAsync(
        SignalTexts texts,
        string headPath,
        IReadOnlyList<string> baseOnly,
        HashSet<string> deletedPaths,
        HashSet<string> consumed,
        CancellationToken ct)
    {
        string? baseText = await texts.TextAsync(SignalSide.Base, headPath, ct).ConfigureAwait(false);
        if (baseText is not null)
        {
            return new SignalFile(headPath, headPath);
        }

        List<string> candidates = [];
        foreach (string basePath in baseOnly)
        {
            if (!consumed.Contains(basePath) && deletedPaths.Contains(basePath))
            {
                candidates.Add(basePath);
            }
        }

        string? fileName = Path.GetFileName(headPath);
        if (candidates.Count is 1)
        {
            return new SignalFile(candidates[0], headPath);
        }

        if (candidates.Count > 1)
        {
            List<string> sameName = WithFileName(candidates, fileName);
            return sameName.Count is 1
                ? new SignalFile(sameName[0], headPath)
                : new SignalFile(BasePath: null, HeadPath: headPath);
        }

        List<string> sameNameDeleted = WithFileName(deletedPaths, fileName);
        return sameNameDeleted.Count is 1
            ? new SignalFile(sameNameDeleted[0], headPath)
            : new SignalFile(BasePath: null, HeadPath: headPath);
    }

    // The paths of a list that have the file name of a head path. The
    // comparison of the names is ordinal, and the order of the paths is
    // kept (#757, #764, R-052).
    private static List<string> WithFileName(IEnumerable<string> paths, string? fileName)
    {
        List<string> sameName = [];
        foreach (string path in paths)
        {
            if (string.Equals(Path.GetFileName(path), fileName, StringComparison.Ordinal))
            {
                sameName.Add(path);
            }
        }

        return sameName;
    }

    // The message of the problem of a path that is not a file at the
    // head: the path and what is wrong with it.
    private static string MissingSettingsPath(string path)
        => $"the gateSignals path '{path}' is not a file at the head revision";
}
