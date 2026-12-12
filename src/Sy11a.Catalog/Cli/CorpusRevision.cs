using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Catalog.Cli;

internal static partial class CorpusRevision
{
    public static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(120);

    // The cap of one answer: the init answers nothing, the fetch answers
    // nothing (--quiet), and the rev-parse answers one object id — a few
    // hundred bytes at most — so 64 KiB is generous, and a git that
    // writes more is refused (the bounded runner's own answer to a
    // breach) instead of buffered whole.
    private const long MaxOutputBytes = 64L * 1024;

    // The fetch's own timeout, in the wording the audit reports: the
    // runner's kind names the breach (a timeout), and the audit says
    // this.
    private static string FetchTimedOut
        => string.Create(CultureInfo.InvariantCulture, $"git fetch timed out after {FetchTimeout.TotalSeconds:0} s");

    // The commit of one corpus entry.
    // - --no-fetch: the entry's `ref`, resolved in the local clone at its
    //   path, as the clone has it.
    // - the fetch (#913): the entry's pinned `commit`, fetched from the
    //   entry's `url` alone into a fresh repository the gate owns, and
    //   verified there. The clone at the entry's path plays no part: its
    //   config — remote.<n>.url, pushurl, url.<x>.insteadOf, an include
    //   or includeIf file, http.* settings, a credential helper — is a
    //   word of the code under review and is never read by the fetch, and
    //   its moving ref is never what is audited. An entry that names no
    //   url and commit is refused, never fetched the old way.
    public static async Task<RevisionResult> ResolveAsync(
        CorpusRepositoryEntry entry,
        bool noFetch,
        CancellationToken cancellationToken)
    {
        if (noFetch)
        {
            return await RevParseCommitAsync(
                AbsoluteCorpusPath(entry.Path!),
                fetchRepository: false,
                entry.Ref!,
                $"ref '{entry.Ref}' does not resolve to a commit",
                cancellationToken).ConfigureAwait(false);
        }

        return await FetchPinnedAsync(entry, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<AtSnapshot?> LoadAtSnapshotAsync(
        string atPath, CancellationToken cancellationToken)
    {
        FileStream stream = File.OpenRead(atPath);
        try
        {
            return await JsonSerializer.DeserializeAsync<AtSnapshot>(
                stream, AuditJson.ReaderOptions, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    // The canonical form of a corpus entry's `url` (#913), or null when it
    // is not one the fetch takes: an absolute https URL with a host and no
    // user part, query or fragment. A user part would put a credential in
    // the corpus file and makes the host hard to read; the smart-http
    // client appends its own path and query to the URL, so a query or a
    // fragment of the corpus is no part of a repository's address. The
    // fetch hands git the canonical AbsoluteUri, never the text as
    // written: the host .NET checked here is the host git dials, with no
    // second parser's reading of an odd spelling (a backslash, a
    // percent-escape) between them.
    internal static string? CanonicalFetchUrl(string? url)
    {
        if (string.IsNullOrEmpty(url)
            || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal)
            || uri.HostNameType is UriHostNameType.Unknown or UriHostNameType.Basic
            || uri.UserInfo.Length is not 0
            || uri.Query.Length is not 0
            || uri.Fragment.Length is not 0)
        {
            return null;
        }

        return uri.AbsoluteUri;
    }

    // A corpus entry's `commit` (#913): a full object id in git's own
    // spelling, 40 lowercase hex digits — never an abbreviation, which the
    // fetch could not name exactly, and never a ref name, which moves.
    internal static bool IsPinnedCommit(string? commit)
        => commit is not null && PinnedCommitRegex.IsMatch(commit);

    // Deletes the gate-owned repository a pinned fetch left for the
    // extraction; a result without one is left alone. A directory that
    // cannot be removed stays behind in the temp directory: the audit's
    // result does not depend on it.
    public static void DeleteFetchedRepository(RevisionResult revision)
    {
        if (revision.FetchedRepository is null)
        {
            return;
        }

        DeleteDirectory(revision.FetchedRepository);
    }

    private const string UnpinnedError =
        "the corpus entry names no \"url\" and \"commit\": the fetch takes its host and its commit from the corpus file alone (#913), never from the clone's own remote config or a moving ref; name both, or run with --no-fetch";

    // The pinned fetch (#913), in a fresh bare repository under the temp
    // directory that the gate creates for this one fetch:
    // 1. `git init --bare` with no template, so the repository's config
    //    is git's own default and nothing of the clone's;
    // 2. `git fetch --depth=1 <url> <commit>:refs/sy11a/corpus`, the URL
    //    and the commit as the corpus file names them, nothing else;
    // 3. `rev-parse --verify <commit>^{commit}` there: the object is in
    //    the repository and it is a commit, and its id is the pinned one.
    // Every object in that repository came over the wire from the corpus
    // host, and index-pack checked each against its id; the clone's object
    // store, alternates and config are never opened. A failure removes
    // the directory here; a success hands it to the caller.
    private static async Task<RevisionResult> FetchPinnedAsync(
        CorpusRepositoryEntry entry,
        CancellationToken cancellationToken)
    {
        string? url = CanonicalFetchUrl(entry.Url);
        if (url is null || !IsPinnedCommit(entry.Commit))
        {
            // The corpus validation has already refused a malformed url or
            // commit; what reaches here is an entry that names neither.
            return RevisionResult.FetchFailed(UnpinnedError);
        }

        string commit = entry.Commit!;
        // mkdtemp: a fresh directory of mode 0700, so no other local user
        // reads the fetched corpus.
        string fetchRepository = Directory.CreateTempSubdirectory("sy11a-catalog-fetch-").FullName;
        bool handedOver = false;
        try
        {
            string? error = await InitFetchRepositoryAsync(fetchRepository, cancellationToken).ConfigureAwait(false)
                ?? await FetchAsync(fetchRepository, url, commit, cancellationToken).ConfigureAwait(false);
            if (error is not null)
            {
                return RevisionResult.FetchFailed(error);
            }

            RevisionResult verified = await RevParseCommitAsync(
                fetchRepository,
                fetchRepository: true,
                commit,
                $"the corpus host's object '{commit}' is not a commit",
                cancellationToken).ConfigureAwait(false);
            if (!verified.IsSuccess)
            {
                return verified;
            }

            // rev-parse of a full object id answers that id; the check
            // says so out loud, so no answer but the pinned commit is ever
            // recorded.
            if (!string.Equals(verified.Sha, commit, StringComparison.Ordinal))
            {
                return RevisionResult.RefNotFound(
                    $"the fetched commit '{verified.Sha}' is not the pinned commit '{commit}'");
            }

            handedOver = true;
            return RevisionResult.Fetched(commit, fetchRepository);
        }
        finally
        {
            if (!handedOver)
            {
                DeleteDirectory(fetchRepository);
            }
        }
    }

    // The init of the gate-owned fetch repository (#913), on the bounded
    // runner (BoundedGit): the git of the run is the runner's own (its
    // full path, resolved with the ownership check), the run is under
    // the runner's deadline and its caps, and a refusal of the runner —
    // a git that could not start, a deadline or a cap breached — is the
    // error the audit reports, not a crash of the tool.
    //
    // The init's own words are the options' typed words now, and the
    // runner places them:
    // - the transport: the init names none, so it takes the runner's
    //   local shape — the environment refuses every transport and the
    //   command line refuses it too (protocol.allow=never). An init
    //   reaches no remote.
    // - the repository the run reads (PinRepositoryPath) and the one
    //   environment word beside it (ExtraEnvironment:
    //   GIT_CONFIG_NOSYSTEM=1). The gate-owned fetch repository by
    //   name — for its init, its fetch and its rev-parse (#913) — is
    //   the pin of the run, and the system config is the one word
    //   beside it; both are set after the environment's strip, which
    //   removed every inherited GIT_* word, so these are the gate's
    //   own:
    //   - GIT_DIR: git uses this directory as the repository and
    //     discovers none — no parent directory's .git, no clone's
    //     config, is read.
    //   - GIT_CONFIG_NOSYSTEM: the system config is no word of the
    //     operator's corpus file either; the shared environment sets
    //     it too (#1446). The operator's global config stays for the
    //     fetch, but only the one under the read-only $HOME and what
    //     it includes (the fetch environment of GitEnvironment drops
    //     XDG_CONFIG_HOME):
    //     the same pair of choices as Deps' GitRunner, the gate's
    //     other https read. The init and the rev-parse are local
    //     reads and get no global config at all.
    private static async Task<string?> InitFetchRepositoryAsync(string fetchRepository, CancellationToken cancellationToken)
    {
        BoundedGit.GitRunOptions options = new(MaxOutputBytes, Deadline: null)
        {
            ExtraEnvironment = [new("GIT_CONFIG_NOSYSTEM", "1")],
            PinRepositoryPath = fetchRepository,
        };

        BoundedGit.GitRun run;
        try
        {
            run = await BoundedGit.RunAsync(
                fetchRepository,
                InitArguments(fetchRepository),
                options,
                cancellationToken).ConfigureAwait(false);
        }
        catch (GitReadException ex)
        {
            // The runner's own refusal, which names the reason — a git
            // that could not start (a missing or a refused one) among
            // them.
            return ex.Message;
        }

        return run.ExitCode is 0
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"git init exit code {run.ExitCode}: {ErrorText(run)}");
    }

    // The fetch of the pinned commit (#913), on the bounded runner: the
    // fetch's own words on the start (its transport, its `-c` pairs, its
    // environment and the repository it reads), and the fetch's own
    // deadline — a corpus host that does not answer must not hold the
    // audit.
    //
    // The fetch is on purpose, and it still happens: it starts through
    // the environment that allows the fetch — whose words stop only the
    // implicit fetch of a missing object (GIT_NO_LAZY_FETCH), never an
    // explicit `git fetch`. The fetch is https-only (GIT_ALLOW_PROTOCOL
    // names https alone); the corpus validation has refused any other
    // scheme already, so the list is a second wall. Prompt and askpass
    // need no word here: that environment has set GIT_TERMINAL_PROMPT=0
    // and the empty GIT_ASKPASS already, and the shared list empties
    // credential.helper.
    //
    // The fetch's own `-c` pairs, ahead of the subcommand: a `-c` on
    // the command line wins over every config file. They ride as the
    // options' extra settings (ExtraConfig), which the runner puts
    // behind its shared list and ahead of the subcommand; no key of
    // them is a key the shared list names, so the config the fetch runs
    // with is the one the fetch had before its words became options.
    // protocol.version=2: a fetch by object id needs it — a protocol 0
    // host refuses a want that no ref advertises unless its own
    // uploadpack.allow*SHA1InWant says otherwise — and a config's
    // protocol.version must not turn the pinned fetch into a refused
    // one.
    // transfer.fsckObjects=true: every received object is checked for
    // well-formedness, so a tree holding a `.git` or `..` entry never
    // reaches git archive and tar.
    // transfer.bundleURI=false: a global fetch.bundleURI cannot add a
    // second source of objects.
    private static async Task<string?> FetchAsync(
        string fetchRepository,
        string url,
        string commit,
        CancellationToken cancellationToken)
    {
        BoundedGit.GitRunOptions options = new(MaxOutputBytes, FetchTimeout)
        {
            Transport = GitTransport.FetchAllowed,
            ExtraConfig =
            [
                new("protocol.version", "2"),
                new("transfer.fsckObjects", "true"),
                new("transfer.bundleURI", "false"),
            ],
            ExtraEnvironment = [new("GIT_CONFIG_NOSYSTEM", "1")],
            PinRepositoryPath = fetchRepository,
        };

        BoundedGit.GitRun run;
        try
        {
            run = await BoundedGit.RunAsync(
                fetchRepository,
                FetchArguments(fetchRepository, url, commit),
                options,
                cancellationToken).ConfigureAwait(false);
        }
        catch (GitReadException ex)
        {
            // The deadline the fetch has, in the wording the audit
            // reports: the kind of the refusal names the breach (the
            // runner's own typed kind, not a word of its message), and
            // the fetch's own wording says how long the fetch had.
            // Every other refusal of the runner is its own answer and
            // names its reason.
            return ex.Kind switch
            {
                GitReadBreachKind.Timeout => FetchTimedOut,
                _ => ex.Message,
            };
        }

        return run.ExitCode is 0
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"git fetch exit code {run.ExitCode}: {ErrorText(run)}");
    }

    // The rev-parse of one revision, on the bounded runner: the commit id
    // the revision names, read in the repository the run is in — the
    // corpus clone of the --no-fetch and the --at paths, the gate's own
    // fetch repository for the pinned fetch. The answer is the id git
    // printed, and only when it is one: a git that answered something
    // else is a ref that does not resolve to a commit, never a guess.
    // Internal: the --at path resolves the snapshot's commit here — the
    // `rev-parse` of the ref, without a fetch.
    internal static async Task<RevisionResult> RevParseCommitAsync(
        string repositoryPath,
        bool fetchRepository,
        string revision,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        // The gate-owned fetch repository is pinned by name; a rev-parse
        // in the corpus clone itself (--no-fetch) pins nothing. The pin
        // (PinRepositoryPath) and the one environment word beside it
        // (GIT_CONFIG_NOSYSTEM) are the two the init and the fetch
        // carry too, and the runner sets them after the environment's
        // strip, so they are the gate's own.
        BoundedGit.GitRunOptions options = new(MaxOutputBytes, Deadline: null)
        {
            ExtraEnvironment = fetchRepository ? [new("GIT_CONFIG_NOSYSTEM", "1")] : [],
            PinRepositoryPath = fetchRepository ? repositoryPath : null,
        };

        BoundedGit.GitRun run;
        try
        {
            run = await BoundedGit.RunAsync(
                repositoryPath,
                RevParseArguments(repositoryPath, revision),
                options,
                cancellationToken).ConfigureAwait(false);
        }
        catch (GitReadException ex)
        {
            // A missing or a refused git is a failure to reach the
            // repository, not a verdict on the ref — reported the way
            // the fetch path reports it, so --no-fetch does not word it
            // as a stale ref. The runner's own answer names the refusal.
            return RevisionResult.FetchFailed(ex.Message);
        }

        string stdout = Encoding.UTF8.GetString(run.OutputBytes()).Trim();
        if (run.ExitCode is 0 && CommitShaRegex.IsMatch(stdout))
        {
            return RevisionResult.Resolved(stdout);
        }

        return RevisionResult.RefNotFound(errorMessage);
    }

    // The corpus path of an entry, absolute (#1246): the corpus file may
    // name a relative path - the schema allows one, and the audit
    // resolves it against its own current directory - and the runner
    // names the repository twice: as the working directory of the run and
    // as the `-C` of its arguments. A relative path would be resolved
    // twice, the second time against the working directory of the run
    // itself, and git would refuse it ("fatal: cannot change to ...").
    // Resolved once here, against the current directory of the audit -
    // the directory the entry's path was read against - so the working
    // directory of the run and its `-C` name the same directory. Internal:
    // the --at path resolves the entry's path here too, before it hands
    // it to the rev-parse.
    internal static string AbsoluteCorpusPath(string path) => Path.GetFullPath(path);

    // The three runs of the corpus fetch, each with `-C` first: the
    // repository the run is in is named on the command line, before the
    // subcommand, so no run depends on the working directory it
    // inherits. The path is absolute (AbsoluteCorpusPath for the corpus
    // clone, the gate's own temp path for the fetch repository), so the
    // `-C` and the working directory the runner sets name the same
    // directory. The git of a run is the runner's own, resolved for that
    // repository: for the pinned fetch that is the gate-owned temp
    // repository, not the corpus clone, so a PATH entry inside the clone
    // is not dropped (git runs its own exec-path first, and the helper
    // and askpass are emptied).
    private static IReadOnlyList<string> InitArguments(string repositoryPath)
        // --template= copies no template directory: no sample hook, and
        // no init.templateDir of a config, lands in the repository.
        => ["-C", repositoryPath, "init", "--quiet", "--bare", "--template="];

    // The fetch's own arguments: the refspec alone says what is fetched,
    // so no tag of the host lands beside it (--no-tags); no
    // fetch.recurseSubmodules or submodule.<name>.recurse of any config
    // makes the fetch recurse (--no-recurse-submodules, as a flag); the
    // audit archives the tree of the one commit, so no history is needed
    // and none is downloaded (--depth=1). The refspec
    // `<commit>:refs/sy11a/corpus` names the object id itself, never a
    // ref of the host: the host either sends that very object or the
    // fetch fails ("not our ref").
    private static IReadOnlyList<string> FetchArguments(string repositoryPath, string url, string commit)
        => ["-C", repositoryPath, "fetch", "--quiet", "--no-tags", "--no-recurse-submodules", "--depth=1", url, commit + ":refs/sy11a/corpus"];

    private static IReadOnlyList<string> RevParseArguments(string repositoryPath, string revision)
        => ["-C", repositoryPath, "rev-parse", "--verify", "--quiet", $"{revision}^{{commit}}"];

    // The stderr of a failed run, as the error string names it: the
    // run's own sanitised text - every control character, backtick and
    // backslash of git's own text escaped, so the repository cannot
    // forge a line of the report - and the runner's note when it kept
    // only a part of it.
    private static string ErrorText(BoundedGit.GitRun run) => run.SanitisedError;

    private static void DeleteDirectory(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [GeneratedRegex("^[0-9a-fA-F]{40}$", RegexOptions.NonBacktracking)]
    private static partial Regex CommitShaRegex { get; }

    [GeneratedRegex("^[0-9a-f]{40}$", RegexOptions.NonBacktracking)]
    private static partial Regex PinnedCommitRegex { get; }
}
