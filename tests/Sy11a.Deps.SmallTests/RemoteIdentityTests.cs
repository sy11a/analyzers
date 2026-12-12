using Sy11a.Deps.Inputs;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The identity of a remote (0011 R-063): the name the document keys a repository's findings by, the name its refs carry and
/// the name its not-checked lines are prefixed with. It is normalised, so it never carries a credential and never spells one
/// remote two ways: the host and the path alone, the user info dropped, the <c>.git</c> suffix of the path dropped — so
/// <c>https://host/owner/repo.git</c>, <c>https://host/owner/repo</c> and <c>git@host:owner/repo.git</c> are one remote, one
/// group and one key. Pure: the text in, the identity out.
/// </summary>
public sealed class RemoteIdentityTests
{
    [Theory]
    [InlineData("https://example.invalid/app.git", "example.invalid/app")]
    [InlineData("https://example.invalid/app", "example.invalid/app")]
    [InlineData("http://example.invalid/app.git", "example.invalid/app")]
    [InlineData("ssh://git@example.invalid/app.git", "example.invalid/app")]
    [InlineData("git://example.invalid/app.git", "example.invalid/app")]
    [InlineData("git@example.invalid:app.git", "example.invalid/app")]
    [InlineData("git@example.invalid:owner/app.git", "example.invalid/owner/app")]
    [InlineData("https://example.invalid:8443/app.git", "example.invalid:8443/app")]
    public void One_remote_is_one_identity_however_it_is_spelled(string remote, string identity)
        => Assert.Equal(identity, RemoteIdentity.Normalize(remote));

    /// <summary>
    /// The shapes a remote may be spelled in that are not the plain url of a host and a path: a credential the url parser
    /// cannot round — one that carries a raw <c>/</c> or an <c>@</c> of its own — an IPv6 host, a port of a scheme the
    /// parser has no default for, an scp-like spelling without a user, a scheme the gate does not read as a remote, and the
    /// empty text. None of them carries a credential into the identity, and none of them is normalised further than the gate
    /// promises.
    /// </summary>
    [Theory]
    [InlineData("https://u:a/b@host/x", "host/x")]
    [InlineData("https://u:a@b@host/x", "host/x")]
    [InlineData("https://[2001:db8::1]/app.git", "[2001:db8::1]/app")]
    [InlineData("https://[2001:db8::1]:8443/app.git", "[2001:db8::1]:8443/app")]
    [InlineData("ssh://host:22/path", "host:22/path")]
    [InlineData("", "")]
    [InlineData("file:///srv/git/app.git", "file:///srv/git/app.git")]
    [InlineData("https://host/x@y", "host/x@y")]
    [InlineData("https://Example.INVALID/App.git", "example.invalid/App")]
    public void A_bad_shape_of_a_remote_is_read_without_a_credential(string remote, string identity)
        => Assert.Equal(identity, RemoteIdentity.Normalize(remote));

    /// <summary>
    /// The scp-like spelling without a user (#1026): <c>host:owner/repo</c> is the remote git reads it as, so it is one identity
    /// with the spelling that carries a user and with the url of the same host and path.
    /// </summary>
    [Theory]
    [InlineData("host:owner/repo")]
    [InlineData("host:owner/repo.git")]
    [InlineData("git@host:owner/repo")]
    [InlineData("git@host:owner/repo.git")]
    [InlineData("https://host/owner/repo")]
    [InlineData("https://host/owner/repo.git")]
    [InlineData("HOST:owner/repo")]
    public void The_userless_scp_spelling_is_one_identity_with_the_user_spelling_and_the_url(string remote)
        => Assert.Equal("host/owner/repo", RemoteIdentity.Normalize(remote));

    [Fact]
    public void The_userless_scp_spelling_of_a_single_segment_path_reads_like_the_user_spelling()
        => Assert.Equal(RemoteIdentity.Normalize("git@host:path"), RemoteIdentity.Normalize("host:path"));

    /// <summary>
    /// The texts the userless read leaves alone (#1026): a colon followed by digits and a slash is a port of the identity the gate
    /// itself writes (<c>host:8443/path</c> must stay a fixed point of the read), a Windows drive is a path, a text with a slash
    /// before its colon is a path, and a text with a <c>://</c> is a url of a scheme the gate does not read as a remote.
    /// </summary>
    [Theory]
    [InlineData("host:1234/app", "host:1234/app")]
    [InlineData("example.invalid:8443/owner/app", "example.invalid:8443/owner/app")]
    [InlineData("C:", "C:")]
    [InlineData("C:\\work\\app", "C:\\work\\app")]
    [InlineData("C:/work/app", "C:/work/app")]
    [InlineData("./host:owner/repo", "./host:owner/repo")]
    [InlineData("/srv/host:owner/repo", "/srv/host:owner/repo")]
    [InlineData("file:///srv/git/app.git", "file:///srv/git/app.git")]
    public void A_text_the_userless_read_must_not_take_for_a_remote_stays_as_it_is(string remote, string identity)
        => Assert.Equal(identity, RemoteIdentity.Normalize(remote));

    [Theory]
    [InlineData("https://host:8443/app")]
    [InlineData("https://host:8443/app.git")]
    [InlineData("host:owner/repo")]
    [InlineData("git@host:owner/repo.git")]
    public void An_identity_the_gate_wrote_is_a_fixed_point_of_the_read(string remote)
    {
        string identity = RemoteIdentity.Normalize(remote);

        Assert.Equal(identity, RemoteIdentity.Normalize(identity));
    }

    [Fact]
    public void The_user_info_of_a_url_is_not_in_the_identity()
        => Assert.Equal("example.invalid/app", RemoteIdentity.Normalize("https://user:s3cr3t-token@example.invalid/app.git"));

    [Fact]
    public void A_text_that_names_no_remote_is_its_own_identity()
        => Assert.Equal("/srv/git/app.git", RemoteIdentity.Normalize("/srv/git/app.git"));

    [Fact]
    public void The_identity_of_an_identity_is_itself()
        => Assert.Equal("example.invalid/app", RemoteIdentity.Normalize(RemoteIdentity.Normalize("https://example.invalid/app.git")));

    [Fact]
    public void The_credentials_of_a_url_in_a_text_are_removed()
    {
        Assert.Equal(
            "fatal: unable to access 'https://example.invalid/app.git/': Could not resolve host: example.invalid",
            RemoteIdentity.StripCredentials(
                "fatal: unable to access 'https://user:s3cr3t-token@example.invalid/app.git/': Could not resolve host: example.invalid"));
    }

    [Fact]
    public void A_text_that_carries_no_credential_is_kept_as_it_stands()
    {
        Assert.Equal(
            "fatal: could not read Username for 'https://example.invalid': terminal prompts disabled",
            RemoteIdentity.StripCredentials("fatal: could not read Username for 'https://example.invalid': terminal prompts disabled"));
    }

    [Fact]
    public void The_credential_of_a_url_the_parser_cannot_read_is_removed_from_a_text()
    {
        Assert.Equal(
            "fatal: unable to access 'https://host/x': Could not resolve host: host",
            RemoteIdentity.StripCredentials(
                "fatal: unable to access 'https://u:a/b@host/x': Could not resolve host: host"));
    }
}
