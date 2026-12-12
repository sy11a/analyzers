using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The one decode of a git's bytes (opus batch 92985711 fold), shared by the stderr sanitiser and the docs client: UTF-8,
/// a leading byte order mark dropped once, a byte that is no UTF-8 replaced.
/// </summary>
public sealed class GitOutputTextTests
{
    // The bytes are spelled in hex: EFBBBF is the byte order mark.
    [Theory]
    [InlineData("EFBBBF6F6B", "ok")]
    [InlineData("EFBBBFEFBBBF78", "\uFEFFx")]
    [InlineData("61EFBBBF", "a\uFEFF")]
    [InlineData("EFBB", "\uFFFD")]
    [InlineData("68FF69", "h\uFFFDi")]
    [InlineData("", "")]
    public void Decode_DropsOneLeadingByteOrderMark_AndReplacesWhatIsNoUtf8(string hex, string text)
        => Assert.Equal(text, GitOutputText.Decode(Convert.FromHexString(hex)));
}
