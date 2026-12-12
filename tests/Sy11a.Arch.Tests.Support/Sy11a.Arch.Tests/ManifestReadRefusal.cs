namespace Sy11a.Arch.Tests;

/// <summary>
/// The one link-safe read of an architecture.yaml that refused the file (#1419, PinnedManifest): no text, the SY-MANIFEST
/// problem in the read's words, and the later parse throwing that same problem instead of reading the file again. Shared by
/// the profile manifest rows (Sy11a.Arch.SmallTests) and the repository pin rows (Sy11a.Arch.Tests.Check), both of which
/// link it: nothing in the support library uses it.
/// </summary>
internal static class ManifestReadRefusal
{
    /// <summary>
    /// Asserts that a read of <paramref name="manifestPath"/> answered no <paramref name="text"/> and the
    /// <paramref name="problem"/> "could not read architecture.yaml at" the path with <paramref name="reason"/>, and that
    /// <paramref name="parse"/> throws <typeparamref name="TException"/> with that problem as its message.
    /// </summary>
    public static void AssertRefused<TException>(string? text, string? problem, Action parse, string manifestPath, string reason)
        where TException : Exception
    {
        string expected = "could not read architecture.yaml at " + manifestPath + ": " + reason;
        Assert.Null(text);
        Assert.Equal(expected, problem);
        Assert.Equal(expected, Assert.Throws<TException>(parse).Message);
    }
}
