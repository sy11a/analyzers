using System.Globalization;

namespace Sy11a.Arch.Cli;

// The generated documents of one load-result project, checked and turned
// into the replay's sources (#1369 S2b, #1377).
//
// Every generator is replayed under the one GeneratorReplayReference, so the
// original identity goes into the hint: "<assembly>/<type>/<hint>" (Roslyn
// accepts '/' in a hint name; ruling Q3 accepts the changed generated-tree
// paths). Each identity half must look like what Roslyn writes there - an
// assembly name and a generator type's full name (IdentityHalf: letters,
// digits, '_', '.', '-', '+' for a nested type, '`' for a generic one, with
// at least one character that is not a '.'; the assembly name may hold a
// space inside it too, IsAssemblyName) - so no half is a separator, a
// '.' or '..' segment or a control character, and no hint can pose as
// another generator's; a hint may not be rooted or hold a '.' or '..'
// segment. Roslyn requires hint names unique per generator, ignoring
// case and with ".cs" appended when missing; a pair that would collide under
// that rule is refused here (SY-SANDBOX), because inside the replay Roslyn
// would drop the second text with only a warning - a silent loss.
internal static class LoadResultGenerated
{
    private const string CSharpExtension = ".cs";

    public static IReadOnlyList<ReplayedSource> Replayed(IReadOnlyList<LoadResultGeneratedDocument>? generated, string project, ref long totalChars)
    {
        HashSet<string> hints = [with(StringComparer.OrdinalIgnoreCase)];
        List<ReplayedSource> sources = [];
        foreach (LoadResultGeneratedDocument document in LoadResultText.List(generated, $"the generated documents of {project}", LoadResultBounds.MaxGeneratedPerProject))
        {
            string hint = ReplayHint(document, project);
            string unique = hint.EndsWith(CSharpExtension, StringComparison.OrdinalIgnoreCase) ? hint : hint + CSharpExtension;
            if (!hints.Add(unique))
            {
                throw LoadResultRefusedException.Sandbox($"project {project} has the generated document {LoadResultText.Shown(hint, "a hint")} twice");
            }

            string text = document.Text ?? throw LoadResultRefusedException.Sandbox($"a generated document of {project} has no text");
            if (text.Length > LoadResultBounds.MaxGeneratedTextChars)
            {
                throw LoadResultRefusedException.Sandbox($"a generated document of {project} is past the bound of {LoadResultText.Count(LoadResultBounds.MaxGeneratedTextChars)} chars");
            }

            totalChars += text.Length;
            if (totalChars > LoadResultBounds.MaxAllGeneratedTextChars)
            {
                throw LoadResultRefusedException.Sandbox("the generated text of the result is past its bound");
            }

            sources.Add(new ReplayedSource(hint, text));
        }

        return sources;
    }

    private static string ReplayHint(LoadResultGeneratedDocument document, string project)
    {
        string generator = LoadResultText.Name(document.Generator, $"a generator of {project}");
        string hint = LoadResultText.Name(document.HintName, $"a generated hint name of {project}");
        string[] identity = generator.Split('|');
        if (identity.Length is not 2 || !IsAssemblyName(identity[0]) || !IsIdentityHalf(identity[1]))
        {
            throw LoadResultRefusedException.Sandbox($"project {project} names the generator {LoadResultText.Shown(generator, "a generator")}, which is not \"<assembly>|<type>\"");
        }

        if (hint[0] is '/' || hint.Contains('\\', StringComparison.Ordinal) || hint.Split('/').Any(segment => segment is "" or "." or ".."))
        {
            throw LoadResultRefusedException.Sandbox($"project {project} has the generated hint name {LoadResultText.Shown(hint, "a hint")}, which is rooted or holds an empty, '.' or '..' segment");
        }

        return $"{identity[0]}/{identity[1]}/{hint}";
    }

    // An assembly name or a generator type's full name as Roslyn spells them
    // in a generated document's path: no separator, no control or format
    // character, and not made of dots alone ("." and ".." are path segments).
    private static bool IsIdentityHalf(string part)
        => part.Any(c => c is not '.') && part.All(c => IsIdentityChar(c));

    // The assembly half may also hold a space inside the name (#1369 review
    // minor 6: an honest assembly name such as "My Generators" was refused),
    // never a leading or trailing one, and never a name of dots and spaces
    // alone; a space is no separator of the hint "<assembly>/<type>/<hint>"
    // or of the identity "<assembly>|<type>", so it cannot pose as either.
    private static bool IsAssemblyName(string part)
    {
        return part.Any(c => c is not ('.' or ' ')) && part[0] is not ' ' && part[^1] is not ' '
            && part.All(c => c is ' ' || IsIdentityChar(c));
    }

    private static bool IsIdentityChar(char c)
    {
        return c is '.' or '_' or '-' or '+' or '`'
            || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter
                or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter
                or UnicodeCategory.LetterNumber or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.NonSpacingMark
                or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.ConnectorPunctuation;
    }
}
