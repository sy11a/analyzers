using Sy11a.Gate;

namespace Sy11a.Deps.Inputs;

// The recognizer of the literal import the evaluated-files walk follows
// (issue #971): an `Import` with no `Sdk` attribute whose `Project`
// names one tracked file of the tree exactly —
//
//   <Import Project="src/App/buildTransitive/App.targets" />
//   <Import Project="$(MSBuildThisFileDirectory)../Shared/Shared.targets"
//           Condition="'$(LoadShared)' == 'true'" />
//
// — a literal relative path, or the importing file's own directory
// through the exact `$(MSBuildThisFileDirectory)` token followed by
// one, with no `$(`, no item list (`@(`), no wildcard (`*` or `?`),
// not rooted, and none
// of the spellings Windows normalizes away (`\` and `:` anywhere, a
// segment ending in `.` or a space — `LiteralRest` below), so `..`
// segments aside the value can only name one path, by the one name
// Windows opens it by, and the walk's resolver answers it against
// the tree. The
// `Condition` is admitted when every part of its fold
// (`MsBuildImport.ConditionParts` — the place's own condition and the
// enclosing `ImportGroup`'s, judged one at a time, review #1090 N1)
// neither mentions
// `TargetFramework` nor names a watched property
// (`MsBuildFile.IsWatchedProperty`), which admits both
// `Exists('the same path')` and `'$(Prop)' == 'value'`. Everything
// else fails closed: the import answers null here and stays refused as
// one the gate does not read. That admission is the evaluated walk's
// (issue #971, and the offender walk reads it the same way); the
// projects read's flatten takes these shapes through `ProjectsRestOf`
// below, with the condition narrowed to the one that is provably true
// at the head (review r34, M1): the same-file `Exists` test, whose
// relative path resolves against the importing file's own directory —
// the base the `Import Project` value resolves against too, so the two
// name one file wherever the importing file sits (review r50 delta, M1:
// refuted — only a PROPERTY's own condition resolves against the
// project's directory, never an import's).
internal static class LiteralImport
{
    // The token that anchors an import to the importing file's own
    // directory, spelled exactly: MSBuild property references are
    // read case-insensitively, but the recognizer is strict like the
    // chain idiom's (`ChainImport`) and fails closed on every other
    // spelling.
    private const string ThisFileDirectory = "$(MSBuildThisFileDirectory)";

    // The tokens a literal rest may not carry: a property reference
    // (`$(`), an item list MSBuild expands (`@(`), a wildcard MSBuild
    // expands (`*` and `?`), and the two characters a Windows path
    // reads as a separator or a drive (`\` and `:`) — the value can
    // then name one path only, by the one name Windows opens it by.
    // `@(` sits beside `$(` as the twin differential's own class
    // (review r40, minor): a rest that names an item — `@(P).csproj`,
    // which the parser reads as that literal text — makes the gate
    // read a literal twin the build never opens, for MSBuild expands
    // the list instead.
    private static readonly string[] _forbiddenTokens = ["$(", "@(", "*", "?", "\\", ":"];

    // The literal relative rest the import names, for the walk to
    // resolve against the importing file's own directory — that is
    // what `MSBuildThisFileDirectory` means there, and a bare relative
    // import resolves there too. Null when the import is not the
    // recognized shape, and the walk refuses it as today. The rest
    // alone is answered: the token, when one sat in front, is already
    // cut, and the caller resolves the rest exactly as a bare relative
    // path.
    internal static string? RestOf(MsBuildImport import)
    {
        if (import.HasSdk
            || import.Project is not { } project
            || LiteralRest(project) is not { } rest
            || !AllowsParts(import))
        {
            return null;
        }

        return rest;
    }

    // Whether every part of the import's folded condition is admitted:
    // each part alone, never the joined text (review #1090, N1). The
    // fold wraps every part in its own parenthesis, and a part that
    // ends in an unclosed `$(Name` — refused alone by `Allows` —
    // reads closed in the joined text, the wrapper's `)` completing
    // the reference; judged per part, the part refuses and the
    // conjunction cannot launder it. An import with no condition
    // carries no parts, so the loop admits it.
    private static bool AllowsParts(MsBuildImport import)
    {
        foreach (string part in import.ConditionParts)
        {
            if (!Allows(part))
            {
                return false;
            }
        }

        return true;
    }

    // The literal rest the projects read's flatten follows (issue
    // #986, review r34 M1): the shape `RestOf` answers for, with the
    // `Condition` narrowed to the one admission the flattened read
    // may take as true — absent, or exactly `Exists('<the path the
    // Project attribute names>')` (`ProvableCondition` below). Every
    // other condition answers
    // null: the import stays an import the resolver refuses as before
    // the flatten followed imports at all (the pre-#986 behavior), for
    // splicing under it would guess the condition true, and a skipped
    // import's file could else replace a declaration the build keeps.
    internal static string? ProjectsRestOf(MsBuildImport import)
    {
        if (RestOf(import) is not { } rest)
        {
            return null;
        }

        return ProvableCondition(import) ? rest : null;
    }

    // Whether the import's `Condition` is one the projects read may
    // splice under (review r34, M1): absent, or exactly
    // `Exists('<the Project value>')` — the one condition that is
    // provably true for the very file the import names, for it asks
    // about that file and the head's tree answers it: true when the
    // blob is carried, false when it is not, either way what MSBuild
    // itself evaluates at the head. The relative path of that `Exists`
    // resolves against the importing file's own directory, the base the
    // `Project` value resolves against too, so the two name one file
    // wherever the importing file sits (review r50 delta, M1: refuted —
    // only a PROPERTY's own condition resolves against the project's
    // directory). A property equality, an `Exists`
    // of another path, any other text — a guess the flattened read
    // refuses to make. `RestOf` answering non-null
    // implies the `Project` value is there; the pattern match is the
    // belt that says so.
    private static bool ProvableCondition(MsBuildImport import)
    {
        return import.Condition is null
            || (import.Project is { } project && ExistsSamePath(import.Condition, project));
    }

    // Whether the condition is exactly `Exists('<project>')`, ordinal:
    // `Exists` spelled exactly, one quote pair around the `Project`
    // value as written — the single and the double quote both, the
    // two shapes MSBuild reads in a condition — with no padding, no
    // second argument and no other call. Every other spelling fails
    // closed into the null `ProjectsRestOf` answers with.
    private static bool ExistsSamePath(string condition, string project)
        => QuotedExists(condition, '\'', project) || QuotedExists(condition, '"', project);

    // The exact-shape check of `ExistsSamePath` for one quote
    // character.
    private static bool QuotedExists(string condition, char quote, string project)
    {
        string open = $"Exists({quote}";
        string close = $"{quote})";
        return condition.StartsWith(open, StringComparison.Ordinal)
            && condition.EndsWith(close, StringComparison.Ordinal)
            && condition.Length == open.Length + close.Length + project.Length
            && string.Equals(
                condition.Substring(open.Length, project.Length),
                project,
                StringComparison.Ordinal);
    }

    // The literal relative rest of one cross-project write's target
    // value (issue #993): the same shape `LiteralRest` admits for an
    // import, with the one difference that a single `/` directly after
    // the exact `$(MSBuildThisFileDirectory)` token is dropped — the
    // token itself ends in the separator, so a value that spells it
    // twice names the same directory the recognizer resolves against —
    // so a write may name its target the way this repository's own
    // shapes do. Null when the value is not the shape: the caller
    // refuses the write, for it names a target the gate cannot read.
    internal static string? TargetRest(string value)
    {
        bool anchored = AnchorsToDefiningFile(value);
        string rest = anchored ? value[ThisFileDirectory.Length..] : value;
        if (anchored && rest.Length is not 0 && rest[0] is '/')
        {
            rest = rest[1..];
        }

        return CleanRest(rest);
    }

    // Whether one cross-project write's target value is anchored at the
    // exact `$(MSBuildThisFileDirectory)` token (issue #993, review r42
    // M2): the token means the directory of the file the value is
    // written in — the DEFINING file, wherever the value is used — so
    // an anchored value keeps that file's own directory, while a bare
    // relative value is resolved against the project the build is on.
    internal static bool AnchorsToDefiningFile(string value)
        => value.StartsWith(ThisFileDirectory, StringComparison.Ordinal);

    // The literal relative rest of one `Project` value, or null when
    // the value is not one: the `$(MSBuildThisFileDirectory)` token cut
    // when the value starts with it exactly, and what remains non-empty,
    // free of `$(` (no property, no function), free of `@(` (no item
    // list), free of the wildcards
    // `*` and `?`, not rooted (no leading `/`), free of `\` and `:`
    // everywhere, and clean of the name endings Windows strips
    // (`SegmentsClean` below), so only `.` and `..` segments can move
    // the path the resolver walks, and the path it reaches is the one
    // Windows opens.
    private static string? LiteralRest(string project)
    {
        string rest = project.StartsWith(ThisFileDirectory, StringComparison.Ordinal)
            ? project[ThisFileDirectory.Length..]
            : project;
        return CleanRest(rest);
    }

    // The shape both rests share: non-empty, free of the forbidden
    // tokens, not rooted, and clean of the name endings Windows strips.
    private static string? CleanRest(string rest)
    {
        if (rest.Length is 0
            || TextTokens.CarriesAny(rest, _forbiddenTokens, static (text, token) => text.Contains(token, StringComparison.Ordinal))
            || rest[0] is '/'
            || !SegmentsClean(rest))
        {
            return null;
        }

        return rest;
    }

    // Whether every `/`-separated segment of the rest is spelled a
    // name Windows keeps verbatim. Win32 normalizes a path by reading
    // `\` as a separator and by stripping from each name its trailing
    // run of `.` and space — `x.props.` and `x.props ` open as
    // `x.props`, `...` as `.` — so a hostile tree can track both
    // twins and leave the gate reading the inert one while the
    // Windows build imports the other: the parser-differential class
    // of `HeadTree.BuildFilesInAnotherCase`'s case twins, refused the
    // same fail-closed way, here in the recognizer — a rest that
    // fails this keeps the recognizer's null, so the import stays the
    // offender walk's "imports a file the gate does not read". Only
    // the `.` and `..` relatives are admitted with their trailing
    // dot: Windows keeps them verbatim, git cannot track them as
    // names, and the documented `../` idiom walks on them.
    private static bool SegmentsClean(string rest)
    {
        foreach (string segment in rest.Split('/'))
        {
            if (segment is not ("." or "..")
                && (segment.EndsWith('.', StringComparison.Ordinal) || segment.EndsWith(' ', StringComparison.Ordinal)))
            {
                return false;
            }
        }

        return true;
    }

    // Whether one condition part (`MsBuildImport.ConditionParts` — a
    // part of the place's fold, issues #1066 and #1067) is text the
    // recognizer answers for: text that neither mentions `TargetFramework` —
    // MSBuild property names are case-insensitive, and the mention is
    // the whole text's, whatever the reference or the string it sits
    // in — nor names a watched property (`MsBuildFile.IsWatchedProperty`)
    // in a `$(Name)` reference. A reference must be a plain name closed
    // by `)` or followed by `.` — a property function on a named
    // property, `$(Prop.Trim())` — and any other shape, an empty name,
    // an unclosed reference, a character the recognizer does not read,
    // fails closed: the condition is not admitted.
    private static bool Allows(string? condition)
    {
        if (condition is null)
        {
            return true;
        }

        if (condition.Contains("TargetFramework", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int at = condition.IndexOf("$(", StringComparison.Ordinal);
        while (at >= 0)
        {
            if (!PlainReference(condition, at + 2, out int end) || MsBuildFile.IsWatchedProperty(condition[(at + 2)..end]))
            {
                return false;
            }

            at = condition.IndexOf("$(", end, StringComparison.Ordinal);
        }

        return true;
    }

    // One `$(Name)` reference of the condition from the index its name
    // starts at: the name is the run of ASCII letters, digits and
    // underscores, and the character that closes the run must be `)` —
    // the plain reference — or `.` — a property function on the named
    // property. False when the shape is any other: the answer's end is
    // where the name (and nothing else) ended, so the scan resumes
    // after it.
    private static bool PlainReference(string condition, int from, out int end)
    {
        end = from;
        while (end < condition.Length && (char.IsAsciiLetterOrDigit(condition[end]) || condition[end] is '_'))
        {
            end++;
        }

        return end > from
            && end < condition.Length
            && condition[end] is ')' or '.';
    }
}
