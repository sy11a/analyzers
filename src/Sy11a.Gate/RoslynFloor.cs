namespace Sy11a.Gate;

// The minimum Roslyn version the gate accepts as the build compiler (R-022).
// 4.8.0 is the compiler of Visual Studio 2022 17.8; below it the engine's
// behaviour is outside the policy audit and the run exits 2 with SY-ROSLYN.
// Public because Meziantou's MA0182 fires on an internal type with no consumer
// inside the same assembly, and Gate's only consumer is sy11a-lint in a separate
// assembly: an InternalsVisibleTo grant does not satisfy the analyzer.
public static class RoslynFloor
{
    public const string VersionString = "4.8.0";

    public static readonly Version Minimum = new(4, 8, 0);

    // Parse a SARIF tool.driver.version string. Real values look like
    // "4.14.0-3.25262.10 (8edf7bf6)", "5.0.0 (abc123)", or just "4.14.0";
    // the leading "major.minor.patch" run is what matters, and the result
    // is normalised to three components so "4.8" parses to 4.8.0 (a .NET
    // Version without an explicit build component reads build as -1 and
    // compares less than 4.8.0). A blank, or a value without any leading
    // major.minor[.patch] run, returns null so the caller can report
    // "unknown".
    public static Version? Parse(string? version)
    {
        if (string.IsNullOrEmpty(version))
        {
            return null;
        }

        // The longest leading run of digits and dots. Stops at the first
        // character that is not a digit or '.' (the dash in "5.0.0-3.25262",
        // the space in "5.0.0 (abc)", the parenthesis, ...). "4.8" -> "4.8",
        // "5.0.0 (abc123)" -> "5.0.0", "4.14.0-3.25262.10" -> "4.14.0".
        int end = 0;
        while (end < version.Length && (char.IsDigit(version[end]) || version[end] == '.'))
        {
            end++;
        }

        if (end is 0)
        {
            return null;
        }

        string leading = version[..end];
        // Drop trailing dots so "4.." still tries as "4".
        leading = leading.TrimEnd('.');
        // Normalise to exactly three components: "4.8" -> "4.8.0",
        // "5.0.0" -> "5.0.0", "1" -> "1.0.0".
        int dots = 0;
        foreach (char c in leading)
        {
            if (c == '.')
            {
                dots++;
            }
        }

        while (dots < 2)
        {
            leading += ".0";
            dots++;
        }

        return Version.TryParse(leading, out Version? parsed) ? parsed : null;
    }
}