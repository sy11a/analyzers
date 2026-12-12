using System.Diagnostics;
using System.Globalization;
using System.Text;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The hostile repositories of #893, built with the real git and no network: a partial clone whose promisor remote would run
/// a command (an ssh <c>core.sshCommand</c>, an <c>ext::</c> remote) or fetch over <c>file://</c> when a missing object is
/// read, and a repository whose <c>refs/replace</c> answer one object with another's content. Every fixture git runs with no
/// inherited <c>GIT_*</c> variable and no user or system configuration; <see cref="RunAsync"/> without a configure step is
/// the plain git of the controls, which the hostile config does reach.
/// </summary>
internal static class HostileRepository
{
    public const string HiddenContent = "hidden-content\n";

    private static string GitPath => GitExecutable.Resolve() ?? throw new InvalidOperationException("git is not on the PATH");

    /// <summary>
    /// Runs git in the directory. <paramref name="configure"/> runs after the arguments are in the start info, the way a
    /// production caller applies its environment; without it the run is the plain git of a control.
    /// </summary>
    public static async Task<FixtureGitRun> RunAsync(
        string directory,
        IReadOnlyList<string> arguments,
        CancellationToken token,
        Action<ProcessStartInfo>? configure = null,
        string? input = null)
    {
        ProcessStartInfo startInfo = new(GitPath)
        {
            WorkingDirectory = directory,
            RedirectStandardInput = input is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach (string key in startInfo.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.Ordinal)).ToList())
        {
            _ = startInfo.Environment.Remove(key);
        }

        // The session's own askpass (a desktop prompt) would block a control that asks for a credential.
        _ = startInfo.Environment.Remove("SSH_ASKPASS");
        _ = startInfo.Environment.Remove("SSH_ASKPASS_REQUIRE");
        startInfo.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        startInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        startInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
        startInfo.Environment["GIT_AUTHOR_NAME"] = "Test Author";
        startInfo.Environment["GIT_AUTHOR_EMAIL"] = "author@example.invalid";
        startInfo.Environment["GIT_AUTHOR_DATE"] = "2026-01-01T00:00:00Z";
        startInfo.Environment["GIT_COMMITTER_NAME"] = "Test Committer";
        startInfo.Environment["GIT_COMMITTER_EMAIL"] = "committer@example.invalid";
        startInfo.Environment["GIT_COMMITTER_DATE"] = "2026-01-01T00:00:00Z";
        startInfo.Environment["LC_ALL"] = "C";
        configure?.Invoke(startInfo);

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        using Process process = new() { StartInfo = startInfo };
        _ = process.Start();
        if (input is not null)
        {
            await process.StandardInput.WriteAsync(input.AsMemory(), timeout.Token);
            process.StandardInput.Close();
        }

        Task<string> stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        Task<string> stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        return new FixtureGitRun(process.ExitCode, await stdout, await stderr);
    }

    /// <summary>
    /// Runs a fixture step that must work, and returns its trimmed output.
    /// </summary>
    public static async Task<string> SetUpAsync(string directory, CancellationToken token, params string[] arguments)
    {
        FixtureGitRun run = await RunAsync(directory, arguments, token);
        Assert.True(run.ExitCode is 0, "fixture git " + string.Join(' ', arguments) + ": " + run.Describe());
        return run.Output.Trim();
    }

    /// <summary>
    /// Writes an executable shell script under the base directory that leaves <paramref name="name"/> as a marker file
    /// next to it and exits with <paramref name="exitCode"/>. Returns the script and the marker.
    /// </summary>
    public static async Task<(string Script, string Marker)> MarkerScriptAsync(string baseDirectory, string name, CancellationToken token, int exitCode = 1)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the marker command is a shell script");
        string marker = Path.Combine(baseDirectory, name + "-ran");
        string script = Path.Combine(baseDirectory, name + ".sh");
        await File.WriteAllTextAsync(
            script,
            string.Create(CultureInfo.InvariantCulture, $"#!/bin/sh\ntouch '{marker}'\nexit {exitCode}\n"),
            token);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return (script, marker);
    }

    /// <summary>
    /// A repository on branch main, its one commit holding <c>a.txt</c> and <c>b.txt</c>. Returns the repository and the
    /// commit.
    /// </summary>
    public static async Task<(string Repository, string Commit)> CreateCommittedAsync(string baseDirectory, string name, CancellationToken token)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the hostile fixtures plant shell commands");
        string repository = Path.Combine(baseDirectory, name);
        _ = Directory.CreateDirectory(repository);
        _ = await SetUpAsync(repository, token, "init", "--quiet", "--initial-branch=main");
        await File.WriteAllTextAsync(Path.Combine(repository, "a.txt"), "a\n", token);
        await File.WriteAllTextAsync(Path.Combine(repository, "b.txt"), "b\n", token);
        _ = await SetUpAsync(repository, token, "add", "a.txt", "b.txt");
        _ = await SetUpAsync(repository, token, "commit", "--quiet", "-m", "one");
        return (repository, await SetUpAsync(repository, token, "rev-parse", "HEAD"));
    }

    /// <summary>
    /// Makes the tracked file stat-dirty: the same content, an mtime the index does not hold, so the next read that
    /// refreshes the index writes it.
    /// </summary>
    public static void MakeStatDirty(string repository, string path)
        => File.SetLastWriteTimeUtc(Path.Combine(repository, path), new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));

    /// <summary>
    /// The armour of a signature git hands to its verifier: a PGP one (<c>gpg.program</c>) or an SSH one
    /// (<c>gpg.ssh.program</c>). No key stands behind either; only the header has to be there.
    /// </summary>
    public static string SignatureHeader(bool ssh)
    {
        return ssh
            ? "gpgsig -----BEGIN SSH SIGNATURE-----\n U1NIU0lH\n -----END SSH SIGNATURE-----\n"
            : "gpgsig -----BEGIN PGP SIGNATURE-----\n \n iQEzBAABCAAdFiEE\n -----END PGP SIGNATURE-----\n";
    }

    /// <summary>
    /// Writes a commit object on top of <paramref name="parent"/> (or a root commit when null), with the tree of
    /// <paramref name="treeish"/> and a <c>gpgsig</c> header, without a key: <c>hash-object -t commit -w</c>. Returns its sha.
    /// </summary>
    public static async Task<string> WriteSignedCommitAsync(
        string repository,
        string treeish,
        string? parent,
        bool ssh,
        string subject,
        CancellationToken token)
    {
        string tree = await SetUpAsync(repository, token, "rev-parse", treeish + "^{tree}");
        StringBuilder text = new();
        _ = text.Append("tree ").Append(tree).Append('\n');
        if (parent is not null)
        {
            _ = text.Append("parent ").Append(parent).Append('\n');
        }

        _ = text.Append("author a <a@example.invalid> 1700000000 +0000\n")
            .Append("committer a <a@example.invalid> 1700000000 +0000\n")
            .Append(SignatureHeader(ssh))
            .Append('\n')
            .Append(subject)
            .Append('\n');
        string file = Path.Combine(Path.GetDirectoryName(repository)!, subject + ".commit");
        await File.WriteAllTextAsync(file, text.ToString(), token);
        return await SetUpAsync(repository, token, "hash-object", "-t", "commit", "-w", "--", file);
    }

    /// <summary>
    /// Arms the signature verifiers in the repository config: <c>log.showSignature=true</c>, <c>gpg.program</c> and
    /// <c>gpg.ssh.program</c> (with the allowed-signers file the SSH verifier needs) as the given marker scripts.
    /// </summary>
    public static async Task ArmSignatureVerifiersAsync(string repository, string gpgScript, string sshScript, CancellationToken token)
    {
        string allowedSigners = Path.Combine(Path.GetDirectoryName(repository)!, "allowed-signers");
        await File.WriteAllTextAsync(allowedSigners, string.Empty, token);
        _ = await SetUpAsync(repository, token, "config", "log.showSignature", "true");
        _ = await SetUpAsync(repository, token, "config", "gpg.program", gpgScript);
        _ = await SetUpAsync(repository, token, "config", "gpg.ssh.program", sshScript);
        _ = await SetUpAsync(repository, token, "config", "gpg.ssh.allowedSignersFile", allowedSigners);
    }

    /// <summary>
    /// A repository on branch main whose one commit holds <c>f.txt</c> as a blob the object store does not have: the oid of
    /// <see cref="HiddenContent"/>, never written.
    /// </summary>
    public static async Task<(string Repository, string Blob)> CreateMissingBlobAsync(string baseDirectory, string name, CancellationToken token)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the hostile fixtures plant shell commands");
        string repository = Path.Combine(baseDirectory, name);
        _ = Directory.CreateDirectory(repository);
        _ = await SetUpAsync(repository, token, "init", "--quiet", "--initial-branch=main");

        string content = Path.Combine(baseDirectory, name + ".content");
        await File.WriteAllTextAsync(content, HiddenContent, token);
        string blob = await SetUpAsync(repository, token, "hash-object", "--", content);
        _ = await SetUpAsync(repository, token, "update-index", "--add", "--cacheinfo", "100644," + blob + ",f.txt");
        string tree = await SetUpAsync(repository, token, "write-tree", "--missing-ok");
        string commit = await SetUpAsync(repository, token, "commit-tree", "-m", "hostile", tree);
        _ = await SetUpAsync(repository, token, "update-ref", "refs/heads/main", commit);

        FixtureGitRun present = await RunAsync(repository, ["cat-file", "-e", blob], token, start => start.Environment["GIT_NO_LAZY_FETCH"] = "1");
        Assert.True(present.ExitCode is not 0, "the hidden blob is in the object store: " + present.Describe());
        return (repository, blob);
    }

    /// <summary>
    /// Makes the repository a partial clone of the promisor remote <c>origin</c> at the given url.
    /// </summary>
    public static async Task MakePromisorAsync(string repository, string url, CancellationToken token)
    {
        _ = await SetUpAsync(repository, token, "config", "extensions.partialClone", "origin");
        _ = await SetUpAsync(repository, token, "config", "remote.origin.promisor", "true");
        _ = await SetUpAsync(repository, token, "config", "remote.origin.url", url);
    }

    /// <summary>
    /// A promisor partial clone over ssh to <c>example.invalid</c> whose <c>core.sshCommand</c> is a script that leaves the
    /// marker (and fails, so nothing is fetched). With <paramref name="allowSsh"/>, its config also says
    /// <c>protocol.ssh.allow=always</c>.
    /// </summary>
    public static async Task<(string Repository, string Blob, string Marker)> CreateSshPromisorAsync(
        string baseDirectory,
        CancellationToken token,
        bool allowSsh = false)
    {
        (string repository, string blob) = await CreateMissingBlobAsync(baseDirectory, "ssh-promisor", token);
        string marker = Path.Combine(baseDirectory, "ssh-command-ran");
        string script = Path.Combine(baseDirectory, "ssh-command.sh");
        await File.WriteAllTextAsync(script, "#!/bin/sh\ntouch '" + marker + "'\nexit 1\n", token);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        await MakePromisorAsync(repository, "ssh://example.invalid/x", token);
        _ = await SetUpAsync(repository, token, "config", "core.sshCommand", script);
        if (allowSsh)
        {
            _ = await SetUpAsync(repository, token, "config", "protocol.ssh.allow", "always");
        }

        return (repository, blob, marker);
    }

    /// <summary>
    /// The url of an <c>ext::</c> remote whose command leaves the marker: <c>sh -c touch marker</c>.
    /// </summary>
    public static string ExtUrl(string marker)
    {
        Assert.DoesNotContain(' ', marker);
        return "ext::sh -c touch% " + marker;
    }

    /// <summary>
    /// A promisor partial clone whose remote is an <c>ext::</c> command that leaves the marker, with
    /// <c>protocol.ext.allow=always</c> in its config.
    /// </summary>
    public static async Task<(string Repository, string Blob, string Marker)> CreateExtPromisorAsync(string baseDirectory, CancellationToken token)
    {
        (string repository, string blob) = await CreateMissingBlobAsync(baseDirectory, "ext-promisor", token);
        string marker = Path.Combine(baseDirectory, "ext-command-ran");
        await MakePromisorAsync(repository, ExtUrl(marker), token);
        _ = await SetUpAsync(repository, token, "config", "protocol.ext.allow", "always");
        return (repository, blob, marker);
    }

    /// <summary>
    /// A source repository on branch main holding <c>f.txt</c> with <see cref="HiddenContent"/>, which serves filters.
    /// Returns the repository, the commit and the blob.
    /// </summary>
    public static async Task<(string Repository, string Commit, string Blob)> CreateSourceAsync(string baseDirectory, CancellationToken token)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the hostile fixtures plant shell commands");
        string source = Path.Combine(baseDirectory, "source");
        _ = Directory.CreateDirectory(source);
        _ = await SetUpAsync(source, token, "init", "--quiet", "--initial-branch=main");
        await File.WriteAllTextAsync(Path.Combine(source, "f.txt"), HiddenContent, token);
        _ = await SetUpAsync(source, token, "add", "f.txt");
        _ = await SetUpAsync(source, token, "commit", "--quiet", "-m", "source");
        _ = await SetUpAsync(source, token, "config", "uploadpack.allowfilter", "true");
        string commit = await SetUpAsync(source, token, "rev-parse", "HEAD");
        string blob = await SetUpAsync(source, token, "rev-parse", "HEAD:f.txt");
        return (source, commit, blob);
    }

    /// <summary>
    /// A real promisor partial clone over <c>file://</c> (<c>--filter=blob:none --no-checkout</c>, so no blob is fetched at
    /// clone time), whose config then says <c>protocol.file.allow=always</c>.
    /// </summary>
    public static async Task<(string Repository, string Blob)> CreateFilePartialCloneAsync(string baseDirectory, CancellationToken token)
    {
        (string source, _, string blob) = await CreateSourceAsync(baseDirectory, token);
        string clone = Path.Combine(baseDirectory, "clone");
        _ = await SetUpAsync(baseDirectory, token, "clone", "--quiet", "--no-checkout", "--no-local", "--filter=blob:none", "file://" + source, clone);
        _ = await SetUpAsync(clone, token, "config", "protocol.file.allow", "always");

        FixtureGitRun present = await RunAsync(clone, ["cat-file", "-e", blob], token, start => start.Environment["GIT_NO_LAZY_FETCH"] = "1");
        Assert.True(present.ExitCode is not 0, "the clone already holds the blob: " + present.Describe());
        return (clone, blob);
    }

    /// <summary>
    /// Whether the object is in the repository's own store, asked without any fetch.
    /// </summary>
    public static async Task<bool> HasObjectAsync(string repository, string oid, CancellationToken token)
    {
        FixtureGitRun run = await RunAsync(repository, ["cat-file", "-e", oid], token, start => start.Environment["GIT_NO_LAZY_FETCH"] = "1");
        return run.ExitCode is 0;
    }

    /// <summary>
    /// Apply, and then GIT_NO_LAZY_FETCH taken out again: what is left are the protocol layers alone.
    /// </summary>
    public static void ApplyWithoutNoLazyFetch(ProcessStartInfo startInfo)
    {
        GitEnvironment.Apply(startInfo, startInfo.WorkingDirectory);
        _ = startInfo.Environment.Remove("GIT_NO_LAZY_FETCH");
    }

    /// <summary>
    /// A parent environment that allows file and ext and says the transport is the user's, set before Apply.
    /// </summary>
    public static void InheritWideProtocols(ProcessStartInfo startInfo)
    {
        startInfo.Environment["GIT_ALLOW_PROTOCOL"] = "file:ext";
        startInfo.Environment["GIT_PROTOCOL_FROM_USER"] = "1";
    }
}
