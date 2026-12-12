using System.Globalization;
using System.Reflection;
using Sy11a.Gate;

namespace Sy11a.Lint.Report;

// #472 decision 0009: the hash gate for the two MSBuild targets files the
// tool ships (sy11a-lint.targets, sy11a.inject.targets). The compute target
// in Sy11a.Lint.csproj writes "<file name> <SHA256 hex>" lines (one per
// file, UPPER-case by GetFileHash) to a tool-targets.txt that the
// AssignTargetPaths registration embeds as Sy11a.Lint.tool-targets.txt.
// The runtime refuses to import a targets file whose bytes differ, so a
// swap between the compute target and the run is caught at the same shape
// PostRestoreClosureCheck closes the analyzer package files (decision
// 0009 #472). The UPPER-case hex is lower-cased here so Verify can
// compare Ordinal against the lowercase SHA-256 HashFileOrNull produces.
// #1369: the same manifest carries the evidence logger the build loads
// (Sy11a.Gate.BuildLogger.dll and its Sy11a.Gate.dll), which GateFilesCheck
// verifies in the tool's directory right before the build.
internal sealed class ToolTargetsManifest
{
    public IReadOnlyDictionary<string, string> ExpectedHashes { get; }

    private ToolTargetsManifest(IReadOnlyDictionary<string, string> expectedHashes) => ExpectedHashes = expectedHashes;

    // Reads Sy11a.Lint.tool-targets.txt from the assembly's embedded
    // resources. Null when the resource is missing (a hand-edited build
    // that did not run the tool-targets hash target). Per-line failures
    // (wrong field count, non-hex hash, non-64-char hash, duplicate
    // name) throw InvalidOperationException with the
    // "sy11a-lint: tool-targets.txt:<line>: <reason>" shape; the caller
    // (VerifyEmbedded) catches and converts to a SY-MANIFEST problem.
    public static ToolTargetsManifest? ReadFromAssembly(Assembly assembly)
    {
        using Stream? stream = assembly.GetManifestResourceStream("Sy11a.Lint.tool-targets.txt");
        if (stream is null)
        {
            return null;
        }

        using StreamReader reader = new(stream);
        return Parse(reader);
    }

    // Parses the embedded file. The text file has the same syntax the
    // build target writes; a test feeds text through here.
    internal static ToolTargetsManifest Parse(TextReader reader)
    {
        Dictionary<string, string> hashes = [with(StringComparer.Ordinal)];
        string? line;
        int lineNumber = 0;
        while ((line = reader.ReadLine()) is not null)
        {
            lineNumber++;
            if (line.Length is 0)
            {
                continue;
            }

            ParseOneLine(line, lineNumber, hashes);
        }

        return new ToolTargetsManifest(hashes);
    }

    // "<file name> <hash>": exactly two space-separated non-empty
    // fields, hash 64 lowercase hex characters. Split with no limit
    // so a 3+-field line reads as malformed (length != 2), not as a
    // 2-field line whose hash field silently slurps the extras. The
    // hash is lower-cased before the hex check so the resource's
    // UPPER-case form MSBuild writes passes; the original casing is
    // echoed in the error message so a hand-edited line is easy to
    // spot.
    private static void ParseOneLine(string line, int lineNumber, Dictionary<string, string> hashes)
    {
        string[] parts = line.Split(' ', StringSplitOptions.None);
        if (parts.Length is not 2 || parts[0].Length is 0 || parts[1].Length is 0)
        {
            Malformed(lineNumber, "line must be '<file name> <hash>' (two non-empty fields)");
        }

        string name = parts[0];
        string hash = parts[1].ToLowerInvariant();
        if (!IsLowerHex64(hash))
        {
            Malformed(lineNumber, $"hash '{parts[1]}' is not 64 hex characters");
        }

        if (hashes.TryAdd(name, hash))
        {
            return;
        }

        Malformed(lineNumber, $"duplicate file name '{name}'");
    }

    // 64 characters, each a lowercase hex digit. The hash is
    // lower-cased before this check so 'A'-'F' would never appear
    // here; a non-64 length is rejected first.
    private static bool IsLowerHex64(string value)
    {
        if (value.Length is not 64)
        {
            return false;
        }

        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            bool isDigit = c is >= '0' and <= '9';
            bool isLowerHex = c is >= 'a' and <= 'f';
            if (!isDigit && !isLowerHex)
            {
                return false;
            }
        }

        return true;
    }

    // Whether the file at <directory>/<fileName> matches the recorded
    // hash. Missing manifest entry -> SY-MANIFEST; missing or
    // unreadable file (HashFileOrNull returns null) -> SY-TRUST;
    // hash mismatch -> SY-TRUST; exact Ordinal match -> null.
    // `path` is OS-combined so the failure messages name the absolute
    // location.
    public ToolProblem? Verify(string directory, string fileName)
        => VerifyHash(directory, fileName, PostRestoreClosureCheck.HashFileOrNull(Path.Combine(directory, fileName)));

    // The same, against a hash the caller already read (null: missing or
    // unreadable) - GateFilesCheck's one read of the file (SingleNameFile,
    // #1417), so the bytes judged are the bytes its link count was read on.
    internal ToolProblem? VerifyHash(string directory, string fileName, string? actual)
    {
        if (!ExpectedHashes.TryGetValue(fileName, out string? expected))
        {
            return new ToolProblem("SY-MANIFEST",
                $"sy11a-lint: the embedded tool-targets manifest has no entry for {fileName}");
        }

        string path = Path.Combine(directory, fileName);
        if (actual is null)
        {
            return new ToolProblem("SY-TRUST", $"{fileName} at {path} is missing");
        }

        return string.Equals(actual, expected, StringComparison.Ordinal)
            ? null
            : new ToolProblem("SY-TRUST",
                $"{fileName} at {path} does not match the hash sy11a-lint was built with");
    }

    // The end-to-end check the caller uses: read the embedded
    // manifest, run Verify, and translate the read-time errors into
    // ToolProblems. Resource missing -> SY-MANIFEST (the runtime has
    // no record of the build's tool targets hashes); a parse failure
    // (InvalidOperationException carries
    // "tool-targets.txt:<line>: <reason>") -> SY-MANIFEST with the
    // same text; the Verify result is returned unchanged otherwise.
    public static ToolProblem? VerifyEmbedded(string directory, string fileName)
    {
        (ToolTargetsManifest? manifest, ToolProblem? problem) = ReadEmbedded();
        return manifest is null ? problem : manifest.Verify(directory, fileName);
    }

    // The same, against a hash the caller already read (VerifyHash).
    internal static ToolProblem? VerifyEmbeddedHash(string directory, string fileName, string? actual)
    {
        (ToolTargetsManifest? manifest, ToolProblem? problem) = ReadEmbedded();
        return manifest is null ? problem : manifest.VerifyHash(directory, fileName, actual);
    }

    // The embedded manifest, or the SY-MANIFEST problem that it is
    // missing or malformed.
    private static (ToolTargetsManifest? Manifest, ToolProblem? Problem) ReadEmbedded()
    {
        ToolTargetsManifest? manifest;
        try
        {
            manifest = ReadFromAssembly(typeof(ToolTargetsManifest).Assembly);
        }
        catch (InvalidOperationException ex)
        {
            return (null, new ToolProblem("SY-MANIFEST", ex.Message));
        }

        return manifest is null
            ? (null, new ToolProblem("SY-MANIFEST", "sy11a-lint has no embedded tool-targets manifest; rebuild sy11a-lint"))
            : (manifest, null);
    }

    private static void Malformed(int lineNumber, string reason)
    {
        throw new InvalidOperationException(
            $"sy11a-lint: tool-targets.txt:{lineNumber.ToString(CultureInfo.InvariantCulture)}: {reason}");
    }
}
