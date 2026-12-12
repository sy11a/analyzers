namespace Sy11a.Metrics;

// The one C# copy of the R-038 file-name check of an EF Core migration (#645). It
// lives in the shared library Sy11a.Metrics, so the Policy analyzer and the lint read
// the same class without the lint referencing an analyzer assembly: an analyzer DLL
// under the lint's tools/ fails the release closure check. Plain C#, netstandard2.0,
// so both readers can use it.
//
// The package's precompiled task (Sy11a.Analyzers.Tasks) reads it through a project
// reference; Sy11a.Metrics.dll ships next to the task. This repository's own build keeps an MSBuild inline-task copy in
// Directory.Build.targets, because an inline task cannot reference an assembly; a
// small test compiles that copy and compares it with this class.
//
// The patterns, in ASCII: ^\d{14}_[A-Za-z_][A-Za-z0-9_-]*\.cs$ and
// ^\d{14}_[A-Za-z_][A-Za-z0-9_-]*\.Designer\.cs$ collapse into one check, and
// ^[A-Za-z_][A-Za-z0-9_]*ModelSnapshot\.cs$ is the identifier stem followed by the
// fixed suffix. EF keeps the name given to `migrations add` verbatim in the file
// name, dashes included (#644).
//
// Public because Meziantou's MA0182 fires on an internal type with no consumer
// inside the same assembly, and this class's consumers are the Policy analyzer and
// the lint, both in other assemblies: an InternalsVisibleTo grant does not satisfy
// the analyzer. The same reason makes Sy11a.Gate's RoslynFloor public.
public static class EfMigrationFileName
{
    // Public for the same reason as the class: the small tests that pin its
    // branches (SYT-COMPLEX, #644) read it from another assembly.
    public static bool IsMatch(string fileName)
        => IsTimestampedMigrationFileName(fileName) || IsModelSnapshotFileName(fileName);

    // <timestamp>_<Name>.cs and <timestamp>_<Name>.Designer.cs.
    private static bool IsTimestampedMigrationFileName(string fileName)
    {
        const int TimestampLength = 14;
        const string DesignerSuffix = ".Designer.cs";
        const string PlainSuffix = ".cs";

        string suffix;
        if (fileName.EndsWith(DesignerSuffix, System.StringComparison.Ordinal))
        {
            suffix = DesignerSuffix;
        }
        else if (fileName.EndsWith(PlainSuffix, System.StringComparison.Ordinal))
        {
            suffix = PlainSuffix;
        }
        else
        {
            return false;
        }

        int stemLength = fileName.Length - suffix.Length;
        if (stemLength < TimestampLength + 2)
        {
            return false;
        }

        for (int i = 0; i < TimestampLength; i++)
        {
            if (fileName[i] is < '0' or > '9')
            {
                return false;
            }
        }

        if (fileName[TimestampLength] is not '_' || !IsIdentifierStart(fileName[TimestampLength + 1]))
        {
            return false;
        }

        for (int i = TimestampLength + 2; i < stemLength; i++)
        {
            if (fileName[i] is not '-' && !IsIdentifierPart(fileName[i]))
            {
                return false;
            }
        }

        return true;
    }

    // <Name>ModelSnapshot.cs.
    private static bool IsModelSnapshotFileName(string fileName)
    {
        const string Suffix = "ModelSnapshot.cs";
        if (!fileName.EndsWith(Suffix, System.StringComparison.Ordinal))
        {
            return false;
        }

        int stemLength = fileName.Length - Suffix.Length;
        if (stemLength < 1 || !IsIdentifierStart(fileName[0]))
        {
            return false;
        }

        for (int i = 1; i < stemLength; i++)
        {
            if (!IsIdentifierPart(fileName[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsIdentifierStart(char c)
        => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or '_';

    private static bool IsIdentifierPart(char c)
        => IsIdentifierStart(c) || c is >= '0' and <= '9';
}
