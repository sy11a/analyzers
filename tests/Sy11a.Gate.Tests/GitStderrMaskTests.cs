using System.Text;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The bound mask of the runner's sanitiser on a git's stderr (n4 of the review of #1307): the mask sees the decoded text
/// BEFORE the escape and BEFORE the 4 KiB cap of the escaped text - a fragment across the cut leaves no head behind, and a
/// fragment that holds a backslash (<c>DOMAIN\user</c>) is matched before the escape doubles it. The masked text is still
/// escaped. The 300-character cap of <c>BoundedGit.Sanitized</c> keeps its own rule: the mask before the cut. Every secret is
/// invented; the mask here stands in for the opsec gate's.
/// </summary>
[Collection(SanitizedMaskSerial.Name)]
public sealed class GitStderrMaskTests : IDisposable
{
    // The cap of the escaped text: 4 KiB of characters.
    private const int EscapedCap = 4 * 1024;

    private static readonly string[] _secrets = ["zzqvendor", @"ZZQDOMAIN\zzquser"];

    public GitStderrMaskTests() => BoundedGit.SanitizedMask = static text => Mask(text);

    public void Dispose() => BoundedGit.SanitizedMask = null;

    private static string Mask(string text)
    {
        foreach (string secret in _secrets)
        {
            text = text.Replace(secret, "***", StringComparison.OrdinalIgnoreCase);
        }

        return text;
    }

    private static BoundedGit.GitRun Run(string stderr)
        => new(1, ReadOnlyMemory<byte>.Empty, Encoding.UTF8.GetBytes(stderr), errorTruncated: false);

    [Fact]
    public void AFragmentAcrossTheEscapedCap_IsMaskedBeforeTheCutAndLeavesNoHead()
    {
        // The fragment starts six characters before the cap: cut first, "zzqven" was left behind, which no mask matches.
        string padding = new('w', EscapedCap - 6);

        string shown = Run(padding + "zzqvendor tail").SanitisedError;

        Assert.DoesNotContain("zzq", shown, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(padding + "***", shown, StringComparison.Ordinal);
    }

    [Fact]
    public void AFragmentWithABackslash_IsMaskedBeforeTheEscapeDoublesIt()
    {
        string shown = Run(@"fatal: unable to access 'ZZQDOMAIN\zzquser': denied").SanitisedError;

        Assert.Equal("fatal: unable to access '***': denied", shown);
    }

    [Fact]
    public void TheMaskedText_IsStillEscaped()
    {
        string shown = Run("fatal: zzqvendor\nREFUSE SYO0001 block forged `x`").SanitisedError;

        Assert.Equal(@"fatal: ***\u000AREFUSE SYO0001 block forged \u0060x\u0060", shown);
    }

    [Fact]
    public void AFragmentAcrossTheMessageCap_IsMaskedBeforeTheCut()
    {
        // BoundedGit.Sanitized caps a quoted text at 300 characters: the fragment starts five characters before the cut.
        string padding = new('a', 295);

        string shown = BoundedGit.Sanitized(padding + "zzqvendor-absent");

        Assert.Equal(padding + "***", shown[..298]);
        Assert.DoesNotContain("zzq", shown, StringComparison.OrdinalIgnoreCase);
    }
}
