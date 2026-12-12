using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Sy11a.Gate;

namespace Sy11a.Git.Inputs;

// The GitHub reader of the gate: every call runs one read-only `gh`
// command, with the arguments on the argument list and no shell.
//
// R-005: the command list is closed. IsReadOnlyCall checks every argument
// list before gh starts, and only the two calls this file builds are on
// the list: `pr view <number> --json <the fields>` and `api
// repos/<owner>/<repo>/issues/<number>`. A call that writes (a field, a
// method other than GET, an input file) is not one of them and cannot
// reach gh.
internal sealed class GhCliReader : IGitHubReader
{
    // How long a gh call may take before the gate gives it up.
    private const int TimeoutSeconds = 30;

    // The cap of gh's stdout: the answer of `gh pr view --json` is one
    // pull request, and GitHub caps a body at 65 536 characters - four
    // bytes each in the worst case - so a mebibyte sits above any
    // honest answer. Past the cap the answer is refused and not cut in
    // half: a JSON that lost its tail is no answer at all.
    //
    // Internal and not private: the test that builds a gh printing past
    // the cap needs the number the reader refuses at.
    internal const int OutputCapBytes = 1024 * 1024;

    // The cap of gh's stderr: it reaches the caller only inside the
    // reason of an unavailable answer, and 64 KiB says everything a gh
    // error says without holding memory for a chatty one. Past it the
    // run is refused, the way an answer past the stdout cap is.
    internal const int ErrorCapBytes = 64 * 1024;

    // The fields `gh pr view` is asked for.
    internal const string PullRequestFields = "number,title,body,baseRefName,headRefName,state";

    // The gh variable that names the repository to answer for. An
    // inherited one would answer for another repository than the working
    // directory holds, so it is stripped. The host is not stripped: it says
    // where the repository lives (a GitHub Enterprise server), not which
    // repository it is, and the token is not stripped either: gh needs it
    // to answer at all.
    private const string RepositoryVariable = "GH_REPO";

    private readonly string _repositoryRoot;

    public GhCliReader(string repositoryRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        _repositoryRoot = repositoryRoot;
    }

    // One gh call: the answer, or the reason it could not be asked.
    public async Task<GitHubAnswer<PullRequestText>> ReadPullRequestAsync(int number, CancellationToken ct)
    {
        IReadOnlyList<string> arguments =
        [
            "pr",
            "view",
            number.ToString(CultureInfo.InvariantCulture),
            "--json",
            PullRequestFields,
        ];

        GhResult result = await RunAsync(arguments, ct).ConfigureAwait(false);
        if (result.UnavailableReason is not null || result.ExitCode is not 0)
        {
            return Failure<PullRequestText>(result);
        }

        try
        {
            return GitHubAnswer<PullRequestText>.Found(ParsePullRequest(result.StandardOutput));
        }
        catch (JsonException ex)
        {
            return GitHubAnswer<PullRequestText>.Unavailable("gh printed an answer the reader does not understand: " + ex.Message);
        }
    }

    // One gh call as well: the answer, or the reason it could not be asked.
    public async Task<GitHubAnswer<bool>> IsPullRequestAsync(string? ownerRepo, int number, CancellationToken ct)
    {
        // The placeholders are gh's own: it fills them from the repository
        // of the working directory.
        string repository = string.IsNullOrWhiteSpace(ownerRepo) ? "{owner}/{repo}" : ownerRepo;
        IReadOnlyList<string> arguments =
        [
            "api",
            $"repos/{repository}/issues/{number.ToString(CultureInfo.InvariantCulture)}",
        ];

        GhResult result = await RunAsync(arguments, ct).ConfigureAwait(false);
        if (result.UnavailableReason is not null || result.ExitCode is not 0)
        {
            return Failure<bool>(result);
        }

        try
        {
            return GitHubAnswer<bool>.Found(IsPullRequest(result.StandardOutput));
        }
        catch (JsonException ex)
        {
            return GitHubAnswer<bool>.Unavailable("gh printed an answer the reader does not understand: " + ex.Message);
        }
    }

    // A gh that failed: "there is none" when it says the pull request or
    // the issue is not there, "cannot be asked" for everything else.
    private static GitHubAnswer<T> Failure<T>(GhResult result)
    {
        if (result.UnavailableReason is { } reason)
        {
            return GitHubAnswer<T>.Unavailable(reason);
        }

        string text = result.StandardError + "\n" + result.StandardOutput;
        if (IsNotFound(text))
        {
            return GitHubAnswer<T>.NotFound;
        }

        return GitHubAnswer<T>.Unavailable(Reason(text, result.ExitCode));
    }

    // The read-only calls of the gate (R-005), in the exact shape this
    // file builds them: `pr view <number> --json <the fields>` and `api
    // repos/<owner>/<repo>/issues/<number>`. The list is closed, so a
    // call that writes cannot reach gh.
    internal static bool IsReadOnlyCall(IReadOnlyList<string> arguments)
    {
        return arguments switch
        {
            ["pr", "view", var number, "--json", PullRequestFields] => IsNumber(number),
            ["api", var path] => IsIssuePath(path),
            _ => false,
        };
    }

    // The number in the argument list: digits only, so that a call carries
    // nothing else.
    private static bool IsNumber(string text)
    {
        if (text.Length is 0)
        {
            return false;
        }

        foreach (char character in text)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    // The path of the api call: `repos/<owner>/<repo>/issues/<number>`.
    private static bool IsIssuePath(string path)
    {
        const string Prefix = "repos/";
        const string Middle = "/issues/";

        if (!path.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        int middle = path.IndexOf(Middle, StringComparison.Ordinal);
        if (middle < 0)
        {
            return false;
        }

        string repository = path[Prefix.Length..middle];
        string number = path[(middle + Middle.Length)..];
        return IsRepository(repository) && IsNumber(number);
    }

    // The repository of the api path: an "owner/repo" pair, or gh's own
    // "{owner}/{repo}" placeholder. Nothing else: each part is made of the
    // characters GitHub allows in a name, and `.` and `..` are no name (a
    // dot segment would make the path leave the repository).
    private static bool IsRepository(string repository)
    {
        if (string.Equals(repository, "{owner}/{repo}", StringComparison.Ordinal))
        {
            return true;
        }

        string[] parts = repository.Split('/');
        return parts.Length is 2 && IsName(parts[0]) && IsName(parts[1]);
    }

    private static bool IsName(string part)
    {
        if (part.Length is 0 || part is "." or "..")
        {
            return false;
        }

        foreach (char character in part)
        {
            bool allowed = char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-';
            if (!allowed)
            {
                return false;
            }
        }

        return true;
    }

    // One gh process: the arguments on the argument list, no shell, and a
    // timeout of its own. #972: gh runs by its resolved full path —
    // ChildProcessStartInfo.ResolveTrustedProgram, the trusted PATH lookup
    // every program the gate starts by name goes through (#951; it delegates
    // to SandboxProgramTrust, whose namespace this layer may not name), with
    // the root-owned, unwritable ownership check on the answer (#1042: a gh
    // planted in ~/.local/bin is refused, not run) — never the
    // bare name this file used to hand the shared factory, whose kernel
    // lookup searched the gate's own, unfiltered PATH (an entry under the
    // checkout would have run a committed gh). No trusted PATH entry
    // holds gh: the same "unavailable" answer a start failure is.
    //
    // The run itself is the gate's bounded runner (BoundedChild): it
    // starts the gh, pumps both pipes from the first moment, caps what
    // they carry, waits under one deadline and kills the TREE when the
    // run passes the deadline or a cap. The reader's own loop - a start,
    // two reads to the end and a kill of the process alone - is gone with
    // it: the gh of the gate starts git of its own, and a child of that
    // child must not outlive the run.
    private async Task<GhResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken ct)
    {
        if (!IsReadOnlyCall(arguments))
        {
            throw new InvalidOperationException(
                "gh " + string.Join(' ', arguments) + " is not a read-only call: the gate runs read-only gh commands only (R-005)");
        }

        (string? ghPath, string? refused) = ChildProcessStartInfo.ResolveTrustedProgram("gh", _repositoryRoot, "gh executable");
        if (ghPath is null)
        {
            return Unavailable(refused ?? "no trusted PATH entry holds gh");
        }

        BoundedChild.Run run = await BoundedChild.RunAsync(
            CreateStartInfo(ghPath, arguments),
            OutputCapBytes,
            ErrorCapBytes,
            TimeSpan.FromSeconds(TimeoutSeconds),
            ct).ConfigureAwait(false);

        if (run.Failure is { } failure)
        {
            return Unavailable(failure);
        }

        (string standardOutput, string standardError) = Decode(run);
        return new GhResult(run.ExitCode, standardOutput, standardError, UnavailableReason: null);
    }

    // The answer of a run as text: the runner reads the pipes as bytes
    // and hands them over as they are, so the reader decodes them here -
    // as UTF-8, the encoding the reader always read its answers with,
    // and leniently (a byte that is not UTF-8 becomes the replacement
    // character, the way its own stream reader answered it).
    private static (string StandardOutput, string StandardError) Decode(BoundedChild.Run run)
        => (Encoding.UTF8.GetString(run.OutputBytes()), Encoding.UTF8.GetString(run.ErrorBytes()));

    // The reason a run had no answer, in the reader's own words: the two
    // the reader has always had (a start that failed, a deadline passed)
    // and the two the bounded runner adds (an answer past a cap). The
    // runner's own wording names the command and the reason; the reader
    // names gh.
    private static GhResult Unavailable(BoundedChild.Failure failure)
    {
        return failure.Kind switch
        {
            BoundedChild.FailureKind.StartFailed => Unavailable("gh failed to start: " + (failure.Error?.Message ?? failure.Message)),
            BoundedChild.FailureKind.TimedOut => Unavailable($"gh timed out after {TimeoutSeconds} s"),
            BoundedChild.FailureKind.OutputOverCap => Unavailable($"gh printed more than {OutputCapBytes} bytes on stdout"),
            BoundedChild.FailureKind.ErrorOverCap => Unavailable($"gh printed more than {ErrorCapBytes} bytes on stderr"),
            _ => Unavailable(failure.Message),
        };
    }

    private ProcessStartInfo CreateStartInfo(string ghPath, IReadOnlyList<string> arguments)
    {
        ProcessStartInfo startInfo = ChildProcessStartInfo.Create(ghPath, arguments, _repositoryRoot);

        // No output encoding here: the bounded runner reads the pipes as
        // bytes (it counts them, and it refuses an answer past its cap),
        // and the reader decodes the answer itself (Decode above).

        // #912: gh is not git, but it starts git — the repository
        // resolution under `pr view` and `api` shells out to it (remote
        // detection, `git config` reads) — and hands this environment to
        // that git, so the child needs the gate's environment (#893):
        // without it no inherited GIT_* variable is stripped (a GIT_DIR
        // of the caller would point gh's git at a foreign repository),
        // and the gate's own words are missing — GIT_NO_LAZY_FETCH,
        // GIT_NO_REPLACE_OBJECTS, GIT_TERMINAL_PROMPT=0, the empty
        // GIT_ALLOW_PROTOCOL with GIT_PROTOCOL_FROM_USER=0 (no transport
        // for a git under gh), and the filtered PATH (#921): gh itself
        // runs by its full path (#972), and the git it starts is then
        // looked up on that PATH — with the trusted git's own directory
        // in front of it (#1219 item 4: PrependTrustedGitDirectory below).
        //
        // The environment-only variant of the gate's environment: the
        // `-c` pairs a git child gets, put in front of the argument list,
        // would land in gh's own arguments, where they configure gh
        // (which has no `-c`) and never the git gh starts — the
        // environment is the one channel that reaches that git. It comes
        // through the gate's ApplyGitEnvironment delegate, not a direct
        // call, because this layer may not name the gate's internal type
        // (SYA0001, tool-layering) — the delegation ResolveProgram made
        // for #972, one copy of the rules. GitEnvironment's header says
        // what that environment guarantees.
        //
        // Before the gh-specific values below: the strip takes none of them
        // (the GH_ family is not the GIT_ family, NO_COLOR is on no list), so
        // the order only mirrors GitEnvironment's own. gh's token and host
        // variables (GH_TOKEN, GITHUB_TOKEN, GH_HOST) survive with them. The
        // shared `-c` settings reach gh's git as GIT_CONFIG_* words too.
        // XDG_CONFIG_HOME does not (#1446): a git before 2.32 would read a
        // planted $XDG_CONFIG_HOME/git/config, so it goes, and gh gets the
        // config directory it would have read its login from as GH_CONFIG_DIR.
        ChildProcessStartInfo.ApplyGitEnvironment(startInfo, _repositoryRoot);

        // #1219 item 4: the git gh starts by name must be the one the
        // gate resolved and checked (root-owned, unwritable by group and
        // others), so its directory goes in front of the PATH the child
        // just got: the child's own lookup answers that git first. It
        // comes after the environment above, which sets that PATH — the
        // prepend works on the PATH the child has, not on the one it
        // had before.
        ChildProcessStartInfo.PrependTrustedGitDirectory(startInfo, _repositoryRoot);

        _ = startInfo.Environment.Remove(RepositoryVariable);

        // gh never asks anything: a call that would wait for an answer
        // fails instead of holding the gate.
        startInfo.Environment["GH_PROMPT_DISABLED"] = "1";
        startInfo.Environment["NO_COLOR"] = "1";
        return startInfo;
    }

    private static GhResult Unavailable(string reason) => new(-1, string.Empty, string.Empty, reason);

    // The JSON of `gh pr view --json`: the fields the gate asked for, read
    // with JsonDocument, so the tool stays NativeAOT-ready (no reflection
    // serializer).
    internal static PullRequestText ParsePullRequest(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        if (root.ValueKind is not JsonValueKind.Object)
        {
            throw new JsonException("gh pr view did not print a pull request");
        }

        return new PullRequestText(
            ReadNumber(root, "number"),
            ReadText(root, "title") ?? string.Empty,
            ReadText(root, "body") ?? string.Empty,
            ReadText(root, "baseRefName"),
            ReadText(root, "headRefName"),
            ReadText(root, "state"));
    }

    // The JSON of `gh api .../issues/<N>`: an issue that is a pull request
    // carries a `pull_request` property.
    internal static bool IsPullRequest(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        if (root.ValueKind is not JsonValueKind.Object)
        {
            throw new JsonException("gh api did not print an issue");
        }

        return root.TryGetProperty("pull_request", out _);
    }

    private static int? ReadNumber(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out JsonElement value) || value.ValueKind is not JsonValueKind.Number)
        {
            return null;
        }

        return value.TryGetInt32(out int number) ? number : null;
    }

    private static string? ReadText(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out JsonElement value) || value.ValueKind is not JsonValueKind.String)
        {
            return null;
        }

        return value.GetString();
    }

    // "There is none": the pull request or the issue is not there. A 404
    // of the REST API answers for the repository as well (a repository the
    // token cannot see is a 404 too), and that is not "there is no issue":
    // the answer names the resource in its documentation_url, and a 404
    // that names another one is "cannot be asked". A 404 that names none
    // stays "there is none". The bare words "Not Found" are no answer by
    // themselves.
    internal static bool IsNotFound(string text)
    {
        if (text.Contains("Could not resolve to a PullRequest", StringComparison.Ordinal))
        {
            return true;
        }

        if (!text.Contains("HTTP 404", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !text.Contains("documentation_url", StringComparison.Ordinal)
            || text.Contains("/issues/", StringComparison.Ordinal);
    }

    // The one line that says why the call failed.
    internal static string Reason(string text, int exitCode)
    {
        string? line = FirstLine(text);
        if (line is null)
        {
            return $"gh exited with code {exitCode.ToString(CultureInfo.InvariantCulture)}";
        }

        if (IsNoGitHubRemote(text))
        {
            return "no git remote points to a GitHub host: " + line;
        }

        return IsAuthenticationFailure(text) ? "gh is not authenticated: " + line : line;
    }

    // gh found no remote on a GitHub host (a local clone, a mirror). Its hint ends in "gh auth login",
    // but gh is logged in; the remote is what is missing.
    internal static bool IsNoGitHubRemote(string text)
    {
        return text.Contains("none of the git remotes", StringComparison.OrdinalIgnoreCase)
            && text.Contains("known GitHub host", StringComparison.OrdinalIgnoreCase);
    }

    internal static string? FirstLine(string text)
    {
        foreach (string line in text.Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length > 0)
            {
                return trimmed;
            }
        }

        return null;
    }

    internal static bool IsAuthenticationFailure(string text)
    {
        if (IsNoGitHubRemote(text))
        {
            return false;
        }

        return text.Contains("auth login", StringComparison.OrdinalIgnoreCase)
            || text.Contains("authentication", StringComparison.OrdinalIgnoreCase)
            || text.Contains("not logged in", StringComparison.OrdinalIgnoreCase)
            || text.Contains("GH_TOKEN", StringComparison.Ordinal);
    }

    // What one gh call answered: its exit code, what it printed on stdout
    // and on stderr, and the reason it could not be asked at all.
    private sealed record GhResult(
        int ExitCode,
        string StandardOutput,
        string StandardError,
        string? UnavailableReason);
}
