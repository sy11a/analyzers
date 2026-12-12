namespace Sy11a.Deps.Inputs;

// The recognizer of the one `Directory.Build` chain import the gate
// follows (issue #966): the documented MSBuild idiom that chains a
// `Directory.Build.props` (or `.targets`) to the next one above —
//
//   <Import Project="$([MSBuild]::GetPathOfFileAbove('Directory.Build.props',
//                                    '$(MSBuildThisFileDirectory)../'))" />
//
// — spelled exactly, and nothing else. Every other spelling — another
// file name, another start directory, the one-argument form, padded
// blanks, double quotes, mixed case, an import that carries a
// `Condition`, an import that carries an `Sdk` attribute (review r34,
// n4: the SDK form is not this idiom, whatever its `Project` names)
// — answers null and stays refused as today, for the gate reads the
// files the idiom names and fails closed on the rest.
internal static class ChainImport
{
    private const string PropsChain =
        "$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))";

    private const string TargetsChain =
        "$([MSBuild]::GetPathOfFileAbove('Directory.Build.targets', '$(MSBuildThisFileDirectory)../'))";

    // The build-file name the import chains to — "Directory.Build.props"
    // or "Directory.Build.targets" — when the import is exactly the
    // idiom: no `Condition`, no `Sdk` attribute (review r34, n4 — the
    // SDK form is not this idiom, and every walk that reads this
    // refuses it), and a `Project` value ordinal-equal, with no
    // trimming, to one of the two spellings above. Null for every
    // other import, which the resolver refuses as it does today.
    internal static string? NameOf(MsBuildImport import)
    {
        if (import.Conditioned || import.HasSdk)
        {
            return null;
        }

        return import.Project switch
        {
            PropsChain => "Directory.Build.props",
            TargetsChain => "Directory.Build.targets",
            _ => null,
        };
    }
}
