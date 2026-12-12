using System.Security.Cryptography;

namespace Sy11a.Gate.BuildLogger;

// The SHA-256 of the files a Csc task receives as AdditionalFiles and AnalyzerConfigFiles (issue #478), taken when the
// task's inputs are logged and again when the task finishes. The gate compares them with the hashes it validated, so a
// file swapped before the compile and restored afterwards no longer passes. A file that changed between the two reads
// gets Unstable instead of a hash, which matches no validated hash. A file that cannot be read, or is larger than
// MaxBytes, gets no entry at all; the gate treats a missing entry as untrusted when hashes are required. Residual: a
// same-user process that swaps the file inside the compile window and restores it before TaskFinished; only a sandbox
// closes that.
internal sealed class CompileInputHashes
{
    public const string Unstable = "unstable";

    // 16 MiB: a Csc AdditionalFiles / AnalyzerConfigFiles entry that exceeds this is treated as untrusted (no entry at
    // all) rather than read - it would dominate the record file and likely is not a real config / source.
    public const long MaxBytes = 16L * 1024 * 1024;

    private readonly string _projectDirectory;
    private readonly Dictionary<string, string> _hashes = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, string> _paths = [with(StringComparer.Ordinal)];

    public CompileInputHashes(string projectDirectory)
    {
        ArgumentNullException.ThrowIfNull(projectDirectory);
        _projectDirectory = projectDirectory;
    }

    // True only for the two Csc parameters whose files the gate validates (issue #478). A Csc
    // task's other inputs (Sources, References, Analyzers, ...) are not the gate's evidence; the
    // list is closed on purpose so a project cannot smuggle hash-checking off an unrelated
    // parameter.
    public static bool IsHashedParameter(string taskName, string parameterName)
    {
        return taskName.Equals(CompilerTaskClassifier.CscTaskName, StringComparison.OrdinalIgnoreCase)
            && (parameterName is "AdditionalFiles" or "AnalyzerConfigFiles");
    }

    // Hashes `itemSpec` resolved under the project root, and stores spec -> hash (keyed by the
    // raw itemSpec, Ordinal) when the hash is not null. An empty itemSpec is ignored. The
    // resolved path goes to _paths so Recheck reads the same file. The keep/collapse decision
    // for that path is HashedPathOf's (#923): same rule as the lint's trust path.
    public void Add(string itemSpec)
    {
        ArgumentNullException.ThrowIfNull(itemSpec);
        if (itemSpec.Length is 0)
        {
            return;
        }

        string path;
        try
        {
            path = HashedPathOf(itemSpec);
        }
        catch (ArgumentException)
        {
            return;
        }

        string? hash = TryHash(path);
        if (hash is null)
        {
            return;
        }

        _hashes[itemSpec] = hash;
        _paths[itemSpec] = path;
    }

    // #923 (ruling of spec 0001, session 2026-10-27, amended in #959): the
    // hashed path follows the same keep/collapse decision as the lint's trust
    // path (BuildEvidencePaths.NormalizeTrustPath), so the logger and the lint
    // keep one rule. A relative spec is combined with the project directory
    // (TrustPathAgreements.JoinedTrustPath, shared with the agreement
    // recorder) and collapsed only when TrustPathPrefixes.Agree(combined) is
    // true or the spec has no `.`/`..` segment; otherwise the combined raw path
    // is kept. The hash still describes the file .NET and csc open, which is the
    // lexical one: .NET collapses `..` before it opens a path, and a probe with
    // the SDK 9.0.115 csc (#937) showed that Roslyn opens the lexical file. A
    // kept raw spelling is refused by the lint in gate mode, so its hash never
    // decides trust. The lint keys these hashes by the same trust path
    // (BuildEvidenceProjects.NormalizedHashes), so it finds them under either
    // spelling.
    private string HashedPathOf(string itemSpec)
    {
        string combined = TrustPathAgreements.JoinedTrustPath(_projectDirectory, itemSpec);
        bool collapse = !TrustPathPrefixes.HasRelativeSegment(itemSpec) || TrustPathPrefixes.Agree(combined);
        return collapse ? Path.GetFullPath(combined) : combined;
    }

    // Re-hashes every file whose stored hash is not already Unstable. A new hash that is null
    // (the file was deleted, became unreadable, or grew past MaxBytes) or differs from the
    // stored one replaces it with Unstable; the gate then treats the file as no longer matching
    // any validated hash.
    public void Recheck()
    {
        foreach (KeyValuePair<string, string> entry in _paths)
        {
            string spec = entry.Key;
            if (_hashes.TryGetValue(spec, out string? current) && current != Unstable)
            {
                string? newHash = TryHash(entry.Value);
                if (newHash is null || newHash != current)
                {
                    _hashes[spec] = Unstable;
                }
            }
        }
    }

    // A copy of the spec -> hash map with an explicit Ordinal comparer, or null when there are
    // no entries at all (the build had no Csc AdditionalFiles / AnalyzerConfigFiles; ToEvidence
    // being null is the gate's signal that hashing was on and produced nothing). The copy
    // takes the comparer from the constructor argument; _hashes is already Ordinal but the
    // explicit one documents the contract.
    public IReadOnlyDictionary<string, string>? ToEvidence()
    {
        if (_hashes.Count is 0)
        {
            return null;
        }

        return new Dictionary<string, string>(_hashes, StringComparer.Ordinal);
    }

    // null when the file does not exist or its length is over MaxBytes, or when the read fails
    // (IOException / UnauthorizedAccessException / NotSupportedException - the file disappeared,
    // became unreadable, or the path is one the platform refuses). ArgumentException covers
    // an invalid path that FileInfo/File.OpenRead reject before touching the file system. The
    // hash is the SHA-256 of the file content in lower-case hex.
    private static string? TryHash(string path)
    {
        try
        {
            FileInfo info = new(path);
            if (!info.Exists || info.Length > MaxBytes)
            {
                return null;
            }

            using FileStream stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
        catch (ArgumentException) { return null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (NotSupportedException) { return null; }
    }
}