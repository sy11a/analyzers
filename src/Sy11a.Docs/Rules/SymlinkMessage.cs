using System.Globalization;
using Sy11a.Docs.Repository;

namespace Sy11a.Docs.Rules;

// The message of a link that resolves to no file of the repository.
//
// The resolver names the reason only, and the rule writes the message:
// the repository layer holds no text of a finding. The message is the one
// of every rule that reads a link: SYD0005 and SYD0001.
internal static class SymlinkMessage
{
    // The message of a link that resolves to no file of the repository:
    // the reason it does not resolve, with the target of the link in it.
    public static string Of(ResolvedFile resolved)
    {
        ArgumentNullException.ThrowIfNull(resolved);

        string target = Sy11a.Gate.ShownText.Of(resolved.Target);

        return resolved.Failure switch
        {
            SymlinkFailure.LeavesRepository => "the symlink target '" + target + "' leaves the repository",
            SymlinkFailure.Loop => "the symlinks from '" + target + "' form a loop",

            // A target above the bound of a target was never read, so
            // there is no text of it to show: the bound itself is the
            // message, and the link counts as dangling.
            SymlinkFailure.TargetTooLong => "the symlink target is longer than "
                + RepositorySnapshot.MaxLinkTargetBytes.ToString("N0", CultureInfo.InvariantCulture)
                + " bytes or is no blob, and counts as dangling",

            // A target that is no tracked file of the repository, and the
            // failure that never comes: a resolution that holds a path
            // is no failure at all.
            _ => "the symlink target '" + target + "' does not resolve to a tracked file",
        };
    }
}
