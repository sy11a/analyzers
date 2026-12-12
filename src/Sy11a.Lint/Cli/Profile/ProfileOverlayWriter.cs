using System.Text;
using Sy11a.Gate;

namespace Sy11a.Lint.Cli.Profile;

// 0006 step 4 plan item 15: the profile overlay. The gate writes the guard-
// checked bytes of `profile.globalconfig` into <tempRoot>/profile/
// sy11a.profile.globalconfig with `is_global = true` and `global_level = 150`,
// and the demotion the policy copies get (every `<key>.severity = error`
// rewritten to `<key>.severity = warning`, CS ids left alone) so a consistency
// rule a profile raises to `error` does not break the build on unchanged
// files of a referenced project (ruling 2026-10-17, "findings never stop the
// build"). The overlay sits above the policy's globalconfig (level 100) and
// below the test-project policy (level 200) and the inject itself (level 300),
// so a profile line a rule's policy line also covers still wins when the
// profile says so.
//
// Written from the text the guard checked (plan item 11: the guard is the
// control, not a hash pin), never re-read from the package folder, and
// re-serialised from the (reason, key, value) lines the guard parses from it
// (#515 item 5), not copied byte for byte: a free comment, a blank line or odd
// whitespace never reaches the overlay, and a parser mismatch between the
// guard and the build cannot carry a line the guard did not classify. A swap
// of the package's `profile.globalconfig` between read and overlay write
// carries the guard-approved text, not the new bytes. The single path + hash pair
// the writer returns is what InjectPolicy registers as the exempt entry for
// the overlay, so ConfigFileScanner can recognise the gate's own file at
// scan time and an unregistered file under <tempRoot>/profile/ is reported
// as a bypass, not trusted.
internal static class ProfileOverlayWriter
{
    // The overlay file's basename (the writer's part of the profile
    // packages root <tempRoot>/profile/, 0006 step 4 S3h). ProfilePackage's
    // fresh-dir check tolerates a pre-existing entry with this name only
    // when it is a regular file that is not a symbolic link - anything else
    // under the packages root is a SY-PROFILE refusal.
    internal const string OverlayFileName = "sy11a.profile.globalconfig";

    // The shared strict UTF-8 encoding (`StrictUtf8.Instance`): no BOM,
    // `throwOnInvalidBytes: true` so a lone surrogate in `checkedText`
    // would fail closed as an `EncoderFallbackException` the same way the
    // previous one-shot path failed closed on a non-UTF-8 byte. The
    // profile-package reader uses the same instance so the bytes the
    // guard sees and the bytes the overlay carries are the same bytes.

    // Writes the overlay under <tempRoot>/profile/<OverlayFileName> and
    // returns the absolute path and the SHA-256 (hex, lowercase) of the
    // exact bytes that landed on disk - the same shape InjectFileWriter uses
    // for the demoted copies and the inject's own globalconfig, so the
    // trust/ConfigFileScanner check has one input shape for every
    // generated file. The directory is created on demand; the file is
    // opened with `FileMode.CreateNew` after the path's pre-existing
    // entry (if any) is deleted, so a symbolic link that appears between
    // the delete and the create makes the write fail (CreateNew refuses
    // to overwrite any pre-existing path) instead of being followed
    // through. `checkedText` is the verified globalconfig text the guard
    // parsed (ProfilePackageFiles.GlobalConfigText), so the bytes that
    // land here are the bytes the guard saw.
    internal static (string Path, string Hash) Write(string tempRoot, string checkedText)
    {
        ArgumentNullException.ThrowIfNull(tempRoot);
        ArgumentNullException.ThrowIfNull(checkedText);

        // One leading U+FEFF is stripped before the demotion step so the
        // profile overlay the build reads carries the BOM-less text the
        // guard saw; Roslyn rejects a BOM in the middle of a file as an
        // invalid character, which would otherwise drop the third (BOM)
        // line of the overlay and silently lose a profile option.
        checkedText = ProfileGuard.StripBom(checkedText);

        string directory = Path.Combine(tempRoot, "profile");
        _ = Directory.CreateDirectory(directory);

        string demoted = InjectFileWriter.DemoteGlobalConfigText(Reserialise(checkedText)).Text;
        string content = "is_global = true\nglobal_level = 150\n" + demoted;
        string path = Path.Combine(tempRoot, "profile", OverlayFileName);

        // The fresh-dir check tolerates a regular file at this name from a
        // previous run. `File.Delete` is a no-op when the path is missing
        // and removes a symbolic link rather than the link's target, so
        // a symlink that appears at the path between the directory probe
        // and this call is dropped (and CreateNew then lands on the path)
        // instead of being written through. A directory at the path makes
        // `File.Delete` throw `IOException` or `UnauthorizedAccessException`
        // (the latter on Linux), which the step-level catch in
        // ProfileOverlayStep turns into a SY-PROFILE problem.
        File.Delete(path);

        byte[] bytes = StrictUtf8.Instance.GetBytes(content);
        using FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes, 0, bytes.Length);

        string hash = InjectFileWriter.Sha256Hex(bytes);
        return (path, hash);
    }

    // The checked text as its parsed lines, one `# reason` comment (when the
    // line has one) above each `key = value`, every key and value on its own
    // trimmed line.
    internal static string Reserialise(string checkedText)
    {
        StringBuilder text = new();
        foreach (ProfileGuardLine line in ProfileGuard.Lines(checkedText))
        {
            if (line.Reason is not null)
            {
                _ = text.Append("# ").Append(line.Reason).Append('\n');
            }

            _ = text.Append(line.Key).Append(" = ").Append(line.Value).Append('\n');
        }

        return text.ToString();
    }
}
