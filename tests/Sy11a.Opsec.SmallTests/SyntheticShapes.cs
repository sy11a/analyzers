namespace Sy11a.Opsec.SmallTests;

/// <summary>
/// The synthetic values the shape rows are written with (case 0013 R-040): every token is a family prefix plus a run of one
/// filler character, built here in code, so no value that could be a real key, address or name is ever written down.
/// </summary>
internal static class SyntheticShapes
{
    /// <summary>
    /// A token of a family: the prefix, then <paramref name="count"/> copies of <paramref name="filler"/>.
    /// </summary>
    public static string Token(string prefix, char filler, int count) => prefix + new string(filler, count);

    /// <summary>
    /// A PEM private-key header with the marker in front of PRIVATE KEY (empty, or "RSA " and its siblings).
    /// </summary>
    public static string PemHeader(string marker) => $"-----BEGIN {marker}PRIVATE KEY-----";

    /// <summary>
    /// One value per SYO0002 shape of the shipped file, at the family's minimal length, with the shape id.
    /// </summary>
    public static IReadOnlyList<(string Id, string Value)> OnePerSecretShape { get; } =
    [
        ("aws-access-key", Token("AKIA", 'Q', 16)),
        ("github-classic", Token("ghp_", 'Q', 36)),
        ("github-fine-grained", Token("github_pat_", 'Q', 82)),
        ("google-api-key", Token("AIza", 'Q', 35)),
        ("openai-api-key", Token("sk-", 'Q', 20)),
        ("pem-private-key", PemHeader("RSA ")),
        ("slack-token", Token("xoxb-", '7', 6) + Token("-", 'Q', 8)),
        ("stripe-live-key", Token("sk_live_", 'Q', 24)),
    ];

    /// <summary>
    /// An email on an invented domain outside the reserved ones: a finding of SYO0003.
    /// </summary>
    public static string PublicEmail { get; } = string.Concat("someone", "@", "zzqcorp", ".io");

    /// <summary>
    /// An IPv4 address outside every reserved block, made of four distinct octets nobody owns in particular.
    /// </summary>
    public static string PublicIpv4 { get; } = string.Join('.', 11, 22, 33, 44);

    /// <summary>
    /// An IPv6 address inside 2000::/3 and outside the documentation prefix.
    /// </summary>
    public static string PublicIpv6 { get; } = string.Concat("2345:6789", "::", "abcd");
}
