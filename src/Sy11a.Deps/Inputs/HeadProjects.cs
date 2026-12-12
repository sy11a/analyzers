using System.Globalization;
using System.Text;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Deps.Inputs;

// The projects of one head, read from git objects (case 0011 R-062,
// plan rulings "Which projects SYV0022 reads", "Excluded projects" and
// "Target frameworks without a build"): the revision's commit is
// resolved and its tree listed once by the caller (`HeadCommit`) and
// shared with the settings read, and every tracked project — whether a
// solution lists it or not — is read with its props chain, the nearest
// `Directory.Build.props` flattened with the files its chain import
// pulls in; the solutions are read only to check that
// every project they list is a blob of the tree. The exclude globs
// of `deps.tfm.excludeProjects` cover the solutions and their listed
// projects as they do the tracked projects: a matched path is not
// read — a matched solution's listing is not checked — but listed as
// excluded, never silently dropped. Everything the
// repository owns is refused, never trusted: a value that cannot be
// read whole is one SYV-TFM problem in `Problems` naming the project
// and the file, a symlink or gitlink where a file is expected is the
// read's own refusal turned into one. The head is read the same way in
// every mode: a framework's end of support is a property of the head,
// not of the change.
internal static class HeadProjects
{
    // The token the raw-text mention checks look for: MSBuild property
    // names are case-insensitive, so the match ignores case, and
    // `TargetFrameworks` contains `TargetFramework`, so one check
    // covers both spellings. The raw check is what a response file —
    // its lines are not XML — and a targets file that will not parse
    // (fail closed) are judged by; a targets file that parses is judged
    // by the narrowed rule instead
    // (`MsBuildDocument.MentionsTargetFramework`, issue #971), for the
    // raw text also carries execution-time and commented text that
    // decides nothing.
    private const string TargetFrameworkToken = "TargetFramework";

    // The names of the switches a response-file argument sets
    // properties through, short and long, the restore ones included
    // (r16, test writer): each sits behind one dash, two dashes or a
    // slash, and `:` follows (below). MSBuild reads the switch names
    // case-insensitively, and so does the match.
    private static readonly string[] _propertySwitchNames = ["p", "property", "rp", "restoreProperty"];

    // The cap of tracked projects one head may carry (review
    // ruling 2026-10-27): each one costs blob reads through git, and
    // a hostile tree of a million tiny projects fits the listing cap
    // while the walk spends hours in git starts. The count is taken
    // before anything is read and before the exclude globs — every
    // tracked project counts, an excluded one as much as a read one
    // — and a tree past the cap is the one SYV-TFM refusal that
    // names the count and the cap.
    private const int MaxProjects = 10_000;

    // The cap of the run's problem list: past it the walk stops and one closing line says more were withheld.
    private const int MaxProblems = 100;

    // The cap of the run's excluded list (review 967 M1): both walks
    // — the solutions and the projects — feed one accumulator, and a
    // hostile head whose settings exclude `**` folds every listed
    // project of every solution into it, past any honest bound. The
    // cap is `MaxProjects`, the head's own ceiling of tracked
    // projects: an honest tree of that many excluded projects still
    // sees every one of them listed (excluded solutions and listed
    // paths that are no blob can push past it into the flag), and
    // each entry is cut to the quoted cap first, so the list holds
    // at most ten thousand short strings — not `MaxListedLines` or
    // `MaxProblems`, which are the report's display caps and would
    // withhold an honest tree's disclosure.
    // Past the cap nothing disappears silently: a withheld flag is
    // carried beside the list for the report's closing line — a flag,
    // not a count, for an exact count of distinct paths would need a
    // set of every arrival, the unbounded memory the cap exists to
    // refuse.
    private const int MaxExcluded = MaxProjects;

    // The cap of imports one project's walk follows, chains and
    // literals together: the evaluated-files walk (review 971, m2) and
    // the projects read's flatten walks (issue #986) — the props chain
    // and the project's own file under one counter — each count their
    // own follows against this same number. Every resolving import is
    // a git blob read — a shared name's text and verdict cache for the
    // whole run, anything else is read anew — and `ProblemLog.Full`
    // stops the walk only between projects, so one hostile project —
    // a file whose literal import names the next, a thousand deep —
    // could else spend the whole run's budget alone. The cap is
    // `MaxProjects`, the head's own ceiling of the same job, bounding
    // the git reads a hostile tree can force — per project here where
    // that one is per head — not `MaxProblems`, which is the report's
    // display cap and would cut a walk short for a count an honest
    // project never reaches: its follows sit in the single digits, as
    // far under ten thousand as one project sits under the head's own
    // project count. Past the cap nothing disappears silently: every
    // further recognized import is one refusal in the follow family's
    // wording, and `ProblemLog`'s own cap closes the report.
    // Internal — not private — so the flatten walk (`PropsChain`)
    // shares the number and the wording.
    internal const int MaxFollowedImports = MaxProjects;

    // The cap of elements one project's flatten walks may emit, all
    // ten lists of the flattened documents together (ruling #986,
    // 2026-10-28): MSBuild re-evaluates a followed file at every
    // import, so a hostile tree makes one file's content stand at many
    // places — the follow cap alone bounds the takes, not the elements
    // they multiply into. The count is taken per emitted element at
    // every level of both flattens — the props chain's and the
    // project's own, one budget for one evaluation — and past it the
    // flatten refuses, one problem naming the project and this bound,
    // never a silent stop; the blob text reads stay cached — the
    // shared names for the whole run (`HeadBlobs`), the followed
    // targets for the project's walk (`PropsChain.Walk`, review r34
    // m2) — and the parse each re-splice re-runs is the work
    // this cap bounds. The constant is `10 * MaxFollowedImports`,
    // judged against the work it bounds — the resolver
    // (`ProjectFrameworks`) walks both flattened documents a fixed
    // handful of linear passes, so a hundred thousand elements is a
    // few hundred thousand record visits, read in moments — and
    // against the sibling caps: an honest project, a chain of a few
    // build files each a few hundred definitions, sits in the low
    // hundreds, as far under the bound as its follows sit under
    // `MaxFollowedImports`, while a hostile tree of ten-element files
    // spliced at every one of the ten thousand takes only just reaches
    // it — any richer file binds sooner. Internal — not private — so
    // the flatten walk (`PropsChain`) shares the number and the
    // wording.
    internal const int MaxFlattenedElements = 10 * MaxFollowedImports;

    // The projects of the head the caller already resolved and listed:
    // the commit and the listing are `HeadCommit`'s to read once per
    // run — its `Tree` is the one index every read walks — so this
    // walk only reads blobs. A head past the project cap is the one
    // refusal of a run that read nothing; an exclude glob that
    // matches leaves the path — a tracked project, a solution or a
    // project one lists — listed but unread (plan ruling
    // "Excluded projects"), and a gitlink is listed as a submodule
    // whose projects are not checked (review 1.4, item 9). The globs
    // are built once here and both walks read them, feeding one
    // excluded list: a tracked project a solution also lists is
    // reached by both, and the answer names it once.
    public static async Task<HeadProjectsResult> ReadAsync(
        HeadCommit head,
        IReadOnlyList<string> excludeGlobs,
        CancellationToken ct)
    {
        HeadTree tree = head.Tree;
        int tracked = tree.Projects().Count;
        if (tracked > MaxProjects)
        {
            // Nothing is read: not a solution, not a blob — the
            // count alone is the run's one SYV-TFM problem.
            return HeadProjectsResult.Refused(string.Create(
                CultureInfo.InvariantCulture,
                $"the head carries {tracked} tracked projects, past the cap of {MaxProjects}; nothing was read"));
        }

        // The solution-level build files (issue #993, R-e of the ruling
        // 2026-10-30): a solution build imports them around every
        // project of the solution — files the gate never reads — so a
        // tree that carries one anywhere refuses whole, before any
        // project is read; reading them is a later improvement, not
        // this one.
        if (tree.SolutionLevelFiles() is [_, ..] solutionLevel)
        {
            return HeadProjectsResult.Refused(SolutionLevelProblem(solutionLevel));
        }

        List<ExcludeGlob> globs = [.. excludeGlobs.Select(pattern => new ExcludeGlob(pattern))];
        HeadBlobs blobs = new(head.Root, tree);
        ProblemLog problems = new();
        ExcludedPaths excluded = new();
        try
        {
            // The one batched blob reader of the run (#934) sits under every read both walks make: it is
            // started by the first blob read and its git dies here, at the walk's end, however the walks
            // answer.
            await ReadSolutionsAsync(tree, blobs, globs, excluded, problems, ct).ConfigureAwait(false);
            return await ReadProjectsAsync(tree, blobs, globs, excluded, problems, ct).ConfigureAwait(false);
        }
        finally
        {
            blobs.Dispose();
        }
    }

    // The one problem of a head that carries solution-level build files
    // (R-e): the files named — a bounded run of them, the count behind
    // — for the report's one line, the same "nothing was read" tail
    // the project cap's refusal carries.
    private static string SolutionLevelProblem(IReadOnlyList<string> files)
    {
        const int named = 5;
        string carried = string.Join(", ", files.Take(named).Select(static file => RepositoryText.Quoted(file)));
        string more = files.Count > named
            ? string.Create(CultureInfo.InvariantCulture, $", and {files.Count - named} more")
            : string.Empty;
        return $"the head carries solution-level build files the gate does not read ({carried}{more}); nothing was read";
    }

    // The projects of the tree, each excluded or read whole: an
    // exclude glob that matches leaves the project in the excluded
    // list the solutions walk already fed (plan ruling "Excluded
    // projects"), and every other one is read with its props and its
    // evaluated files — a project the read refused contributes its
    // problem and nothing else. Once the problem log is full no
    // further project is read: the run ends with its problems
    // (exit 2) either way, and one hostile tree cannot swamp the
    // report. A path both walks excluded — a tracked project a
    // solution also lists — is deduped at arrival.
    private static async Task<HeadProjectsResult> ReadProjectsAsync(
        HeadTree tree,
        HeadBlobs blobs,
        List<ExcludeGlob> globs,
        ExcludedPaths excluded,
        ProblemLog problems,
        CancellationToken ct)
    {
        List<HeadProject> projects = [];
        foreach (string path in tree.Projects())
        {
            if (problems.Full)
            {
                problems.WithheldMore();
                break;
            }

            if (globs.Exists(glob => glob.Matches(path)))
            {
                excluded.Add(path);
                continue;
            }

            HeadProject? project = await ReadProjectAsync(tree, blobs, path, problems, ct).ConfigureAwait(false);
            if (project is not null)
            {
                projects.Add(project);
            }
        }

        // The gitlinks beside them (review 1.4, item 9): each is a
        // submodule whose projects the listing does not carry, so
        // the caller lists it as not checked. The withheld flag of
        // the capped excluded list rides beside it.
        return new HeadProjectsResult(projects, excluded.ToList(), excluded.Withheld, tree.Gitlinks(), problems.ToList());
    }

    // One project: its own text, its props chain and its own document
    // flattened (`PropsChain`), the files MSBuild evaluates around it,
    // and then the resolution of the frameworks it all declares. Any
    // refusal along the way is one problem naming the project, and the
    // project is not answered for.
    private static async Task<HeadProject?> ReadProjectAsync(
        HeadTree tree,
        HeadBlobs blobs,
        string path,
        ProblemLog problems,
        CancellationToken ct)
    {
        BlobText project = await blobs.ReadAsync(path, ct).ConfigureAwait(false);
        if (project.Problem is { } problem)
        {
            problems.Add(problem);
            return null;
        }

        if (CaseRefused(tree, path, problems))
        {
            return null;
        }

        // One walk state for the project's two flatten walks (issue
        // #986): the props chain first, the project's own file after
        // it, in MSBuild's evaluation order — the followed-import and
        // element counts of `PropsChain.Walk`'s comment, and the
        // cycle guard the recursion's own stack answers.
        PropsChain.Walk walk = new();
        PropsChainResult? props = await PropsChainOfAsync(tree, blobs, path, walk, ct).ConfigureAwait(false);
        if (props?.Problem is { } propsProblem)
        {
            problems.Add(propsProblem);
            return null;
        }

        bool overridden = await ReadEvaluatedFilesAsync(tree, blobs, path, problems, ct).ConfigureAwait(false);
        if (overridden)
        {
            return null;
        }

        MsBuildDocument? flattened = await ProjectDocumentAsync(tree, blobs, path, project.Text!, walk, problems, ct).ConfigureAwait(false);
        return flattened is null ? null : await ResolveAsync(path, flattened, props?.Document, blobs, problems, ct).ConfigureAwait(false);
    }

    // The case twins of the files around one project: a build file in
    // another case (a tracked `directory.build.props`, or a
    // `Directory.Build.props` under a directory whose segments differ
    // in case only) that MSBuild imports on a case-insensitive file
    // system while the gate's ordinal lookups miss it, and a tracked
    // file directly under the project's own `obj/` directory in
    // another case (review 1.4, item 3), where a case-insensitive
    // checkout resolves the extensions imports the gate reads at the
    // exact `obj/` only. One problem for each, naming the file and the
    // exact spelling to rename it to; true when the project is not
    // read past them.
    private static bool CaseRefused(HeadTree tree, string path, ProblemLog problems)
    {
        foreach ((string file, string renameTo) in tree.BuildFilesInAnotherCase(path))
        {
            problems.Add($"{RepositoryText.Quoted(file)}: a build file in a different case; rename it to {RepositoryText.Quoted(renameTo)}");
        }

        if (tree.ObjFilesInAnotherCase(path) is not [_, ..] carried)
        {
            return false;
        }

        foreach ((string file, string renameTo) in carried)
        {
            problems.Add($"{RepositoryText.Quoted(file)}: the obj directory in a different case; rename it to {RepositoryText.Quoted(renameTo)}");
        }

        return true;
    }

    // The project's own document, flattened with the props walk's
    // state (issue #986): the project's recognized literal imports —
    // the projects read's shapes (`LiteralImport.ProjectsRestOf`,
    // whose condition admission is narrower than the evaluated walk's,
    // review r34 M1: no `Condition`, or exactly `Exists('<the path
    // the Project names>')` — whose relative path resolves against
    // the importing file's own directory, the base the `Project` value
    // resolves against too, so the two name one file wherever the
    // importing file sits (review r50 delta, M1: refuted — only a
    // PROPERTY's own condition resolves against the project's
    // directory)) — are resolved against its own
    // directory, followed and spliced in at their place
    // (`PropsChain.FlattenedOfAsync`), so the resolver sees the project's
    // evaluation with their content in it. A refused flatten — a
    // followed import the tree does not answer, XML that will not
    // read — is one problem naming the project, like the props
    // chain's own refusals, and the project is not answered for.
    private static async Task<MsBuildDocument?> ProjectDocumentAsync(
        HeadTree tree,
        HeadBlobs blobs,
        string path,
        string projectText,
        PropsChain.Walk walk,
        ProblemLog problems,
        CancellationToken ct)
    {
        try
        {
            PropsChainResult flattened = await PropsChain.FlattenedOfAsync(tree, blobs, path, projectText, walk, new PropsChain.ImportPath(), chainsFollowed: false, lookup: false, ct).ConfigureAwait(false);
            if (flattened.Problem is { } problem)
            {
                problems.Add($"{RepositoryText.Quoted(path)}: {problem}");
                return null;
            }

            return flattened.Document;
        }
        catch (TfmUnreadableException ex)
        {
            problems.Add(ex.Message);
            return null;
        }
    }

    // The project's props chain, flattened (`PropsChain`): null when no
    // `Directory.Build.props` sits above the project, and a refused
    // read — a blob the tree does not give whole, an import the chain
    // cannot resolve — as one problem naming the project, like the
    // props read problem of old. The walk state is the project's own,
    // shared with the project's own flatten (issue #986). XML that
    // will not read is the safe reader's own refusal naming the file,
    // returned as the problem the same way.
    private static async Task<PropsChainResult?> PropsChainOfAsync(
        HeadTree tree,
        HeadBlobs blobs,
        string path,
        PropsChain.Walk walk,
        CancellationToken ct)
    {
        string? propsPath = tree.NearestProps(path);
        if (propsPath is null)
        {
            return null;
        }

        try
        {
            PropsChainResult chain = await PropsChain.FlattenedAsync(tree, blobs, propsPath, walk, new PropsChain.ImportPath(), lookup: false, ct).ConfigureAwait(false);
            return chain.Problem is { } problem
                ? PropsChainResult.Refused($"{RepositoryText.Quoted(path)}: {problem}")
                : chain;
        }
        catch (TfmUnreadableException ex)
        {
            return PropsChainResult.Refused(ex.Message);
        }
    }

    // Every file MSBuild evaluates around the project that no `Import`
    // of the two files the gate reads names (review: 
    // 2026-10-27): the `Directory.Build.rsp` of the project's directory
    // and its ancestors and the NEAREST ancestor's
    // `Directory.Build.targets`, the only one MSBuild imports (review
    // r45, m1), the nearest `Directory.Packages.props` that NuGet.props
    // imports after the Directory.Build.props the gate reads, and the
    // tracked `<project>.*.props` and `<project>.*.targets` of the
    // project's own `obj/` and its `<project>.user`. One that mentions
    // the property in a position MSBuild evaluates may decide the value
    // (issue #971): a declaration — an element the reader collected as
    // evaluated — or a stray outside a `Target`/`UsingTask` subtree;
    // the same names inside one are execution-time text, and text in
    // comments or attributes decides nothing — none of it is a mention
    // — and a response file, whose lines are not XML, is judged on its
    // whole text. One that sets a watched name
    // (`MsBuildFile.IsWatchedProperty`) — an element of the XML kinds
    // wherever it sits, a property switch of the response file —
    // may set the frameworks or move a build file MSBuild
    // imports after the project (review 1.4, item 1): each is one
    // problem naming the project and the file's place, and the
    // project's own declaration is not read further. One that imports
    // is the same refusal — an `Import` or an SDK in the XML kinds, an
    // `@` include in the response file, brings a file the gate does not
    // open into the evaluation after the project (review 1.4, item 2)
    // — unless the import is one the walk recognizes: the chain idiom
    // (issue #966) or a literal import of a tracked file (issue #971);
    // the file each resolves to joins this walk and is checked the
    // same way, recursively. A `Directory.Build` or packages file
    // several projects share is read and checked once, its verdict
    // cached beside its text (review 1.4-r15, item 3); the project's
    // own `obj/` and user files are neither cached nor their checks
    // remembered, for no other project reads them, and a followed
    // file is checked by the same rule: cached when its name is one of
    // the four, read and checked anew when not. One that carries
    // a crossing task (issue #993, ruling 2026-10-30) — any element
    // inside a `Target` that carries a `Projects` attribute — is one
    // problem naming the task, the file and the line, unless the
    // allowlist contract clears it (`CrossProjectWriteRules`),
    // which the walk asks here for the verdict is the file's own text
    // alone; the R-d item metadata, the R-f `Exec` commands and inline
    // `UsingTask` elements are the verdict's own offenders, judged
    // from the file's text with the rest. The imports the walk
    // follows are capped per project (review 971, m2): past
    // `MaxFollowedImports` every further recognized import is one
    // refusal in the family's wording, never a silent skip.
    private static async Task<bool> ReadEvaluatedFilesAsync(
        HeadTree tree,
        HeadBlobs blobs,
        string path,
        ProblemLog problems,
        CancellationToken ct)
    {
        bool refused = false;
        HashSet<string> visited = [with(StringComparer.Ordinal)];
        FollowedImports followed = new();
        foreach (string file in tree.EvaluatedFiles(path))
        {
            refused |= await CheckEvaluatedFileAsync(tree, blobs, path, file, visited, followed, problems, ct).ConfigureAwait(false);
        }

        return refused;
    }

    // One evaluated file, checked and its followed imports followed
    // (issues #966 and #971): the file's own check first, then each
    // recognized chain import and literal import it carries resolved
    // against the tree, its target checked the same way, recursively —
    // a followed target is a file MSBuild evaluates after the project
    // exactly as its source is. The visited set
    // holds every path this project's walk has checked: the nearest
    // ancestor `Directory.Build.targets` is in
    // `HeadTree.EvaluatedFiles`' own list already, and one file is
    // never checked twice for one project — while a farther ancestor's
    // `Directory.Build.targets` (reached only through the nearest's
    // own chain-up import, review r45, m1) and a
    // `Directory.Build.props` a targets file chains to are in no list
    // and join here — and the same set is the belt that holds the
    // recursion there, for the chain is strictly upward and no path
    // can honestly repeat. The followed-imports log carried beside it
    // is the belt for the rest (review 971, m2): whatever a hostile
    // tree's files import, one project's walk follows at most
    // `MaxFollowedImports` of them, and each further recognized
    // import is one refusal, never a silent skip.
    private static async Task<bool> CheckEvaluatedFileAsync(
        HeadTree tree,
        HeadBlobs blobs,
        string path,
        string file,
        HashSet<string> visited,
        FollowedImports followed,
        ProblemLog problems,
        CancellationToken ct)
    {
        if (!visited.Add(file))
        {
            return false;
        }

        BlobText text = await blobs.ReadAsync(file, ct).ConfigureAwait(false);
        if (text.Problem is { } problem)
        {
            problems.Add($"{RepositoryText.Quoted(path)}: {problem}");
            return true;
        }

        // The check is the file's own whatever reads it (`CheckSharedFile`
        // below), so the shared names are checked once and the verdict
        // cached; the project's own `obj/` and user files are checked
        // each time.
        SharedVerdict verdict = HeadBlobs.Shared(file)
            ? await blobs.VerdictAsync(
                file,
                static (sharedFile, sharedText) => CheckSharedFile(sharedFile, sharedText),
                ct).ConfigureAwait(false)
            : CheckSharedFile(file, text.Text!);
        bool refused = false;
        if (verdict.MentionsTargetFramework)
        {
            problems.Add($"{RepositoryText.Quoted(path)}: '{RepositoryText.Quoted(file)}' mentions TargetFramework, so it may set the target frameworks");
            refused = true;
        }

        if (verdict.Offender is { } offender)
        {
            problems.Add($"{RepositoryText.Quoted(path)}: {offender}");
            refused = true;
        }

        refused |= await RefuseCrossProjectWriteAsync(blobs, path, verdict, problems, ct).ConfigureAwait(false);

        refused |= await FollowAsync(tree, blobs, path, file, verdict.ChainImports ?? [], visited, followed, problems, ct).ConfigureAwait(false);
        refused |= await FollowAsync(tree, blobs, path, file, verdict.LiteralImports ?? [], visited, followed, problems, ct).ConfigureAwait(false);

        return refused;
    }

    // The crossing task one evaluated file carries (issue #993, ruling
    // 2026-10-30): the first write the allowlist contract does not
    // clear is the one problem, naming the task, the file its call
    // sits in and the line. The contract asks the head's other
    // projects — reads the verdict's own text-only check cannot make —
    // so it runs here, per project, over the writes the verdict
    // carries; the verdict stays a function of the file's text alone,
    // cached beside it as ever. The contract's set is the project's
    // own (`CrossProjectWriteRules`), not the carrying document's: a
    // `$(Name)` entry is judged against everything the walk reads for
    // the project, the props chain, the project and the evaluated
    // files beside it.
    private static async Task<bool> RefuseCrossProjectWriteAsync(
        HeadBlobs blobs,
        string path,
        SharedVerdict verdict,
        ProblemLog problems,
        CancellationToken ct)
    {
        if (verdict.Document is not { } document)
        {
            return false;
        }

        foreach (MsBuildCrossProjectWrite write in document.CrossProjectWrites)
        {
            if (await blobs.Rules.ExemptsAsync(path, write, ct).ConfigureAwait(false))
            {
                continue;
            }

            problems.Add($"{RepositoryText.Quoted(path)}: {CrossProjectWrites.ProblemOf(write)}");
            return true;
        }

        return false;
    }

    // Every recognized import of one checked file (issues #966 and
    // #971), the two kinds in one walk: the chain idiom (issue #966)
    // is resolved against the tree from the importing file's own place
    // — `NextAncestorOf` walks the directories above it — and the
    // literal path (issue #971) against the directory it sits in
    // (`ResolvedBlobOf`) — a target that answers joins the walk
    // (`CheckEvaluatedFileAsync` again, the visited set the dedupe and
    // the belt), and one that does not answer is one problem naming
    // the project, the import's place and the name it looked for,
    // like every other refusal here (`ImportRefusal` below, each kind
    // in its own words). One past the walk's follow cap is one problem
    // too (`CappedImportProblem`), answered before the resolution: a
    // recognized import the walk will not follow is always a refusal,
    // never a silent skip (review 971, m2).
    private static async Task<bool> FollowAsync(
        HeadTree tree,
        HeadBlobs blobs,
        string path,
        string file,
        IReadOnlyList<FollowedImport> imports,
        HashSet<string> visited,
        FollowedImports followed,
        ProblemLog problems,
        CancellationToken ct)
    {
        bool refused = false;
        foreach (FollowedImport import in imports)
        {
            if (!followed.Take())
            {
                problems.Add($"{RepositoryText.Quoted(path)}: {CappedImportProblem(file, import.Line)}");
                refused = true;
                continue;
            }

            string? target = import.Kind is ImportKind.Chain
                ? tree.NextAncestorOf(import.Rest, file)
                : tree.ResolvedBlobOf(import.Rest, file);
            if (target is null)
            {
                problems.Add(ImportRefusal(path, file, import));
                refused = true;
                continue;
            }

            refused |= await CheckEvaluatedFileAsync(tree, blobs, path, target, visited, followed, problems, ct).ConfigureAwait(false);
        }

        return refused;
    }

    // The refusal of one recognized import the walk did not follow: the
    // chain idiom's wording (issue #966) and the literal path's (issue
    // #971), each naming the project, the import's place and the name
    // it looked for — the chain arm calls the flatten's one source for
    // its wording (`PropsChain.UnresolvableChain`, issue #976, review
    // r21 nit 5), so the two walks' messages cannot drift apart.
    private static string ImportRefusal(string path, string file, FollowedImport import)
    {
        return import.Kind is ImportKind.Chain
            ? $"{RepositoryText.Quoted(path)}: {PropsChain.UnresolvableChain(file, import.Line, import.Name)}"
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{RepositoryText.Quoted(path)}: the Import at {RepositoryText.Quoted(file)}:{import.Line} names {RepositoryText.Quoted(import.Name)}, which is not a blob in the repository");
    }

    // One recognized import past the follow cap (review 971, m2): the
    // refusal the walks answer it with instead of following — the
    // follow family's shape, naming the import's place and the cap, so
    // nothing past the cap disappears silently. One wording for every
    // walk that counts follows against `MaxFollowedImports` — the
    // evaluated-files walk here, the flatten walks in `PropsChain`
    // (review r34, n5: one source, both callers) — and the caller
    // prefixes the project's name. Internal — not private — for the
    // flatten walk's calls.
    internal static string CappedImportProblem(string file, int line)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"the Import at {RepositoryText.Quoted(file)}:{line} is past the cap of {MaxFollowedImports} followed imports for one project, so the gate follows it no further");
    }

    // The verdict of one evaluated file's check, computed from its
    // text alone: whether the text mentions the property in a position
    // that may decide the value (issue #971 — a parsed XML file by
    // `MsBuildDocument.MentionsTargetFramework`, a response file or an
    // unparseable one by the raw token, fail closed), the first
    // offender it carries as the fragment the per-project problems
    // prefix with the project's name, and the recognized imports it
    // carries — the chain idioms and the literal imports, each with its
    // name and line — for the walk to follow (issues #966 and #971).
    // Every part is the file's own whatever project reads it, so the
    // shared names' verdict is computed once and cached beside their
    // text (review 1.4-r15, item 3); a null offender is a clean file,
    // and the response file carries no followed imports.
    private static SharedVerdict CheckSharedFile(string file, string text)
    {
        return IsResponseFile(file)
            ? new SharedVerdict(
                text.Contains(TargetFrameworkToken, StringComparison.OrdinalIgnoreCase),
                ResponseFileOffender(file, text),
                [],
                [])
            : XmlVerdict(file, text);
    }

    // One XML file's verdict, from the one parse the mention judgment,
    // the offender walk and the followed-import lists all read: text
    // that will not parse is the safe reader's own refusal naming the
    // file, carried as the offender fragment like any other, with no
    // import the gate could follow out of a file it cannot read — and
    // the mention falls back to the raw token, fail closed, for a file
    // that will not parse cannot be judged by its positions.
    private static SharedVerdict XmlVerdict(string file, string text)
    {
        MsBuildDocument document;
        try
        {
            document = MsBuildFile.Read(file, text);
        }
        catch (TfmUnreadableException ex)
        {
            return new SharedVerdict(
                text.Contains(TargetFrameworkToken, StringComparison.OrdinalIgnoreCase),
                ex.Message,
                [],
                []);
        }

        return new SharedVerdict(
            document.MentionsTargetFramework,
            XmlFileOffender(file, document),
            ChainImportsOf(document),
            LiteralImportsOf(document),
            document);
    }

    // The recognized chain imports of one parsed file, in file order
    // (issue #966): the name and the line of each `Import` the one
    // idiom recognizer (`ChainImport`) answers for.
    private static IReadOnlyList<FollowedImport> ChainImportsOf(MsBuildDocument document)
    {
        List<FollowedImport> chains = [];
        foreach (MsBuildImport import in document.Imports)
        {
            if (ChainImport.NameOf(import) is { } name)
            {
                chains.Add(new FollowedImport(import.Line, name, name, ImportKind.Chain));
            }
        }

        return chains;
    }

    // The recognized literal imports of one parsed file, in file order
    // (issue #971): the `Project` value as written and the line of each
    // `Import` the literal recognizer (`LiteralImport`) answers for,
    // with the rest the walk resolves against the importing file's own
    // directory. No chain import reaches here: the idiom's `Project`
    // value carries `$(` — the property the literal recognizer refuses
    // — so the two recognizers answer for disjoint imports.
    private static IReadOnlyList<FollowedImport> LiteralImportsOf(MsBuildDocument document)
    {
        List<FollowedImport> literals = [];
        foreach (MsBuildImport import in document.Imports)
        {
            if (import.Project is { } project && LiteralImport.RestOf(import) is { } rest)
            {
                literals.Add(new FollowedImport(import.Line, project, rest, ImportKind.Literal));
            }
        }

        return literals;
    }

    // One response file: MSBuild reads each of its lines as command
    // line arguments — blanks separate them outside quotes, quotes
    // wrap blanks and are dropped — so the gate meets every argument
    // the build meets (r16, minors 1 and 2, nit 3). An argument that
    // starts with `@` includes another response file MSBuild reads
    // and the gate does not, wherever in the line it sits; one that
    // is a property switch — `-p:`, `/property:`, `--rp:`, ... —
    // names what the gate refuses to let a read build file decide
    // (review 1.4, item 1). The first offender is the fragment
    // returned, naming the file and the line; the caller prefixes
    // the project and adds it as the one problem. Null when every
    // line is clean. The lines end where MSBuild's reader ends them —
    // CRLF, a lone CR or LF, nothing else — so a CR inside a comment
    // line starts a line the gate reads too.
    private static string? ResponseFileOffender(string file, string text)
    {
        int line = 0;
        string lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        foreach (string one in lines.Split('\n'))
        {
            line++;
            if (LineOffender(file, line, one) is { } offender)
            {
                return offender;
            }
        }

        return null;
    }

    // One line of a response file, read the way MSBuild reads it (its
    // line ending already cut by ResponseFileOffender): a line whose
    // first non-blank character is `#` skipped as the comment MSBuild
    // skips (review 1.4-r17, item 1), then the arguments of
    // `SplitArguments` checked in order. A quote the line ends inside
    // closes no argument: a shape the gate cannot read the way the
    // build does, refused as one that will
    // not parse unless a complete argument before it already
    // offended — the first offender in reading order. A watched kind
    // always carries its name; the closing arm of the switch takes
    // every shape that will not parse and the one that cannot
    // happen, and refuses both.
    private static string? LineOffender(string file, int line, string one)
    {
        if (one.TrimStart().StartsWith('#', StringComparison.Ordinal))
        {
            return null;
        }

        List<string> arguments = [];
        ResponseArgument kind = SplitArguments(one, arguments)
            ? ResponseArgument.Clean
            : ResponseArgument.WontParse;
        string? watched = null;
        foreach (string argument in arguments)
        {
            ResponseArgument argumentKind = CheckArgument(argument, out string? argumentWatched);
            if (argumentKind is not ResponseArgument.Clean)
            {
                kind = argumentKind;
                watched = argumentWatched;
                break;
            }
        }

        return kind switch
        {
            ResponseArgument.Clean => null,
            ResponseArgument.Include => string.Create(
                CultureInfo.InvariantCulture,
                $"the response-file include at {RepositoryText.Quoted(file)}:{line} includes a file the gate does not read"),
            ResponseArgument.Watched when watched is { } name => string.Create(
                CultureInfo.InvariantCulture,
                $"the response-file property '{RepositoryText.Quoted(name)}' at {RepositoryText.Quoted(file)}:{line} may set the target frameworks or change the files MSBuild imports"),
            _ => string.Create(
                CultureInfo.InvariantCulture,
                $"the response-file property at {RepositoryText.Quoted(file)}:{line} will not parse, so it may set the target frameworks or change the files MSBuild imports"),
        };
    }

    // The arguments one line of a response file splits into, the way
    // MSBuild's splitter makes them: a blank outside quotes ends an
    // argument, every other character joins the one it sits in, and a
    // quote toggles the wrapping and is dropped — an argument may
    // carry blanks that sat inside quotes, and no quote survives into
    // it. Only arguments the line closed are appended, so the tail a
    // quote left open never becomes one; false answers that open
    // quote.
    private static bool SplitArguments(string line, List<string> arguments)
    {
        StringBuilder? argument = null;
        bool quoted = false;
        foreach (char character in line)
        {
            if (character is '"')
            {
                quoted = !quoted;
                argument ??= new StringBuilder();
            }
            else if (quoted || !char.IsWhiteSpace(character))
            {
                argument ??= new StringBuilder();
                argument.Append(character);
            }
            else if (argument is not null)
            {
                arguments.Add(argument.ToString());
                argument = null;
            }
        }

        if (quoted)
        {
            return false;
        }

        if (argument is null)
        {
            return true;
        }

        arguments.Add(argument.ToString());
        return true;
    }

    // One argument of a response-file line: one that starts with `@`
    // is an include of a response file MSBuild reads and the gate
    // does not, wherever in the line it sits (r16, minor 1); every
    // other shape is the property-switch question below.
    private static ResponseArgument CheckArgument(string argument, out string? watched)
    {
        watched = null;
        if (argument.Length is 0)
        {
            return ResponseArgument.Clean;
        }

        if (argument[0] is '@')
        {
            return ResponseArgument.Include;
        }

        return PropertySwitchKind(argument, out watched);
    }

    // Whether an argument is a property switch, and what it carries:
    // the lead-in of a switch — one dash, two dashes or a slash —
    // then a name of `_propertySwitchNames` any case, then `:` and
    // the value the build reads as a list of properties (r16, minor
    // 2, test writer). The same name without the `:` is a shape
    // MSBuild does not take a separate value for: it fails closed,
    // for the gate cannot say what the build reads it as.
    private static ResponseArgument PropertySwitchKind(string argument, out string? watched)
    {
        watched = null;
        int leadIn = SwitchLeadInLength(argument);
        if (leadIn is 0)
        {
            return ResponseArgument.Clean;
        }

        string body = argument[leadIn..];
        foreach (string name in _propertySwitchNames)
        {
            if (body.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return ResponseArgument.WontParse;
            }

            if (body.Length > name.Length
                && body[name.Length] is ':'
                && body[..name.Length].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return WatchedNameKind(body[(name.Length + 1)..], out watched);
            }
        }

        return ResponseArgument.Clean;
    }

    // The lead-in of a switch — two dashes, one dash or a slash — as
    // its length; zero when the argument starts with none of them.
    // The caller answers for the argument being non-empty.
    private static int SwitchLeadInLength(string argument)
    {
        if (argument.StartsWith("--", StringComparison.Ordinal))
        {
            return 2;
        }

        return argument[0] is '-' or '/' ? 1 : 0;
    }

    // The names one property switch sets, every one of them asked:
    // the build reads the switch's value as a `;`- or `,`-separated
    // list of `name=value` pairs and sets each name, so the watched
    // kind (`MsBuildFile.IsWatchedProperty`) is asked per name — a
    // watched name may set the target frameworks or change the files
    // MSBuild imports after the project (review 1.4, item 1). A
    // segment without `=` — the first, or one behind a pair whose
    // value then held the separator — an empty name, a name with a
    // blank inside, or a value that names nothing at all, is a shape
    // the gate cannot read the way the build does: it fails closed.
    private static ResponseArgument WatchedNameKind(string value, out string? watched)
    {
        watched = null;
        bool named = false;
        foreach (string segment in value.Split(';', ','))
        {
            if (segment.Length is 0)
            {
                continue;
            }

            int eq = segment.IndexOf('=', StringComparison.Ordinal);
            if (eq < 0)
            {
                return ResponseArgument.WontParse;
            }

            string name = segment[..eq].Trim();
            if (name.Length is 0 || name.Any(static character => char.IsWhiteSpace(character)))
            {
                return ResponseArgument.WontParse;
            }

            named = true;
            if (MsBuildFile.IsWatchedProperty(name))
            {
                watched = name;
                return ResponseArgument.Watched;
            }
        }

        return named ? ResponseArgument.Clean : ResponseArgument.WontParse;
    }

    // Every name a response file's property switches set (issue #993,
    // R-a of the ruling 2026-10-30), read the way the offender walk
    // reads the same lines — the same splitter, the same switch names,
    // the same lead-ins — for the crossing task's contract: a name a
    // `-p:` switch sets is a definition that rides MSBuild's property
    // table above every file the tree carries, so the contract refuses
    // a `$(Name)` entry one of them sets. Null when a line or a switch
    // will not parse, or a line includes another response file the
    // gate does not read — the shape whose names the gate cannot read,
    // answered by the set's fail-closed refusal. Internal — not
    // private — for the contract's own read (`CrossProjectWriteRules`).
    internal static string[]? SwitchPropertyNamesOf(string text)
    {
        List<string> names = [];
        string lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        foreach (string one in lines.Split('\n'))
        {
            if (one.TrimStart().StartsWith('#', StringComparison.Ordinal))
            {
                continue;
            }

            List<string> arguments = [];
            if (!SplitArguments(one, arguments))
            {
                return null;
            }

            foreach (string argument in arguments)
            {
                if (!SwitchNamesOf(argument, names))
                {
                    return null;
                }
            }
        }

        return [.. names];
    }

    // One argument's property-switch names, appended: false when the
    // argument is an include — a response file the gate does not read,
    // its names unknown — or a switch whose value the gate cannot read
    // the way the build does. The switch shapes are `PropertySwitchKind`'s
    // own, judged for names instead of watched kinds.
    private static bool SwitchNamesOf(string argument, List<string> names)
    {
        if (argument.Length is 0)
        {
            return true;
        }

        if (argument[0] is '@')
        {
            return false;
        }

        int leadIn = SwitchLeadInLength(argument);
        if (leadIn is 0)
        {
            return true;
        }

        string body = argument[leadIn..];
        foreach (string name in _propertySwitchNames)
        {
            if (body.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (body.Length > name.Length
                && body[name.Length] is ':'
                && body[..name.Length].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return SwitchValueNames(body[(name.Length + 1)..], names);
            }
        }

        return true;
    }

    // The names one switch's value sets, appended: the build reads the
    // value as a `;`- or `,`-separated list of `name=value` pairs and
    // sets each name; a segment the gate cannot read — no `=`, an
    // empty name, a name with a blank inside, or a value that names
    // nothing at all — answers false, the fail-closed unknown.
    private static bool SwitchValueNames(string value, List<string> names)
    {
        bool named = false;
        foreach (string segment in value.Split(';', ','))
        {
            if (segment.Length is 0)
            {
                continue;
            }

            int eq = segment.IndexOf('=', StringComparison.Ordinal);
            if (eq < 0)
            {
                return false;
            }

            string name = segment[..eq].Trim();
            if (name.Length is 0 || name.Any(static character => char.IsWhiteSpace(character)))
            {
                return false;
            }

            named = true;
            names.Add(name);
        }

        return named;
    }

    // One XML file MSBuild evaluates around the project, read whole
    // through `MsBuildFile` (review 1.4, item 2): an `Import` it
    // carries — or, when it carries none, an SDK it declares, the
    // root's `Sdk` attribute, an `Sdk` element, an `Import`'s `Sdk` —
    // resolves to props or targets the gate does not open, evaluated
    // after the project where they may set the frameworks; and a
    // definition of a watched name (`MsBuildFile.IsWatchedProperty`)
    // it carries — an import hook that moves a build file MSBuild
    // imports, a name that overrides the moniker, in a group MSBuild
    // evaluates or anywhere else (review 1.4, item 1) — may set the
    // frameworks or move the imports the same way. An `Import` that is
    // exactly the one recognized chain idiom is none of this (issue
    // #966), and neither is one the literal recognizer answers for
    // (issue #971): the walk above follows the file each resolves to
    // and checks it there, so both imports are skipped here — every
    // other spelling refuses as the rest. The first of any kind is the
    // fragment returned, naming its place; the caller prefixes the
    // project and adds it as the one problem. XML that will not read
    // is the safe reader's own refusal naming the file, carried as the
    // fragment by `XmlVerdict` like any other offender. An `Import`
    // whose ancestry runs through a `Choose` branch — `When` and
    // `Otherwise` take no `Import` as a child, MSBuild errors on the
    // element there (MSB4067), the file never evaluates — is refused
    // before any of the judgments below (`MsBuildInvalidPlaceImport`,
    // review #1090, M1), for no judgment about a file that does not
    // evaluate stands. Null when the file carries none.
    private static string? XmlFileOffender(string file, MsBuildDocument document)
    {
        if (document.InvalidPlaceImports is [{ } invalid, ..])
        {
            return invalid.Refusal();
        }

        foreach (MsBuildImport import in document.Imports)
        {
            if (ChainImport.NameOf(import) is null && LiteralImport.RestOf(import) is null)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"the Import at {RepositoryText.Quoted(file)}:{import.Line} imports a file the gate does not read");
            }
        }

        if (FirstWatched(document) is { } watched)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"the property '{RepositoryText.Quoted(watched.Name)}' at {RepositoryText.Quoted(file)}:{watched.Line} may set the target frameworks or change the files MSBuild imports");
        }

        // The R-d and R-f strays of the #993 contract (ruling
        // 2026-10-30), judged from the file's text alone like the
        // watched names above: the first of each list is the fragment.
        if (document.StrayItemMetadata is [{ } metadata, ..])
        {
            return CrossProjectWrites.MetadataProblemOf(metadata);
        }

        if (document.Execs is [{ } exec, ..])
        {
            return CrossProjectWrites.ExecProblemOf(exec);
        }

        if (document.CodeTasks is [{ } codeTask, ..])
        {
            return CrossProjectWrites.CodeTaskProblemOf(codeTask);
        }

        if (document.Sdks is not [{ } sdk, ..])
        {
            return null;
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"the Sdk '{RepositoryText.Quoted(sdk.Name)}' at {RepositoryText.Quoted(file)}:{sdk.Line} imports a file the gate does not read");
    }

    // The first definition of a watched name one evaluated file
    // carries: the stray list keeps only watched names by
    // construction, the property list is in file order, so the first
    // match of each is that list's earliest, and the earlier `Order`
    // of the two is the file's first (review 1.4, item 1).
    private static MsBuildProperty? FirstWatched(MsBuildDocument document)
    {
        MsBuildProperty? first = document.StrayProperties is [{ } stray, ..] ? stray : null;
        foreach (MsBuildProperty property in document.Properties)
        {
            if (MsBuildFile.IsWatchedProperty(property.Name))
            {
                return first is { } earlier && earlier.Order < property.Order ? earlier : property;
            }
        }

        return first;
    }

    // Whether an evaluated file is the response file: its lines are
    // switches, not XML, so it is the one kind read for its lines
    // alone. Internal — not private — for the crossing task's contract
    // reads the same names' switch lists (issue #993, R-a).
    internal static bool IsResponseFile(string file)
        => HeadTree.FileName(file) is "Directory.Build.rsp";

    // The frameworks of the flattened documents that were read: the
    // resolver's own refusals name the project and the value. The
    // crossing task comes first (issue #993, ruling 2026-10-30): a
    // write the documents carry that the allowlist contract does not
    // clear is the one problem — the contract asks the head's other
    // projects, a read this walk owns and the pure resolver cannot —
    // and the writes it cleared are handed to the resolver as its
    // exempt set, so its own arm of the same rule stays the belt that
    // answers for a write this pre-check never sees.
    private static async Task<HeadProject?> ResolveAsync(
        string path,
        MsBuildDocument project,
        MsBuildDocument? props,
        HeadBlobs blobs,
        ProblemLog problems,
        CancellationToken ct)
    {
        HashSet<MsBuildCrossProjectWrite> exempt = [];
        foreach (MsBuildCrossProjectWrite write in Writes(props, project))
        {
            if (await blobs.Rules.ExemptsAsync(path, write, ct).ConfigureAwait(false))
            {
                exempt.Add(write);
                continue;
            }

            problems.Add($"{RepositoryText.Quoted(path)}: {CrossProjectWrites.ProblemOf(write)}");
            return null;
        }

        ProjectFrameworksResult frameworks = ProjectFrameworks.Resolve(path, project, props, write => exempt.Contains(write));
        if (frameworks.IsRefused)
        {
            problems.Add(frameworks.Problem!);
            return null;
        }

        return new HeadProject(path, frameworks);
    }

    // The crossing tasks of the two documents in MSBuild's evaluation
    // order — the props chain's first, the project's last — for the
    // contract judges each against the project's own set, never the
    // carrying document's.
    private static IEnumerable<MsBuildCrossProjectWrite> Writes(MsBuildDocument? props, MsBuildDocument project)
    {
        if (props is not null)
        {
            foreach (MsBuildCrossProjectWrite write in props.CrossProjectWrites)
            {
                yield return write;
            }
        }

        foreach (MsBuildCrossProjectWrite write in project.CrossProjectWrites)
        {
            yield return write;
        }
    }

    // Every solution of the tree (plan ruling "Which projects SYV0022
    // reads"): each is read only to check that every project it lists
    // is a blob of the tree — a missing one is a project the head does
    // not carry, and the head, not the solution, is what the gate
    // reads. A solution an exclude glob matches is not read at all —
    // its listing is not checked — and its path joins the excluded
    // list, like every path the globs hide (plan ruling "Excluded
    // projects").
    private static async Task ReadSolutionsAsync(
        HeadTree tree,
        HeadBlobs blobs,
        List<ExcludeGlob> globs,
        ExcludedPaths excluded,
        ProblemLog problems,
        CancellationToken ct)
    {
        foreach (string solution in tree.Solutions())
        {
            if (globs.Exists(glob => glob.Matches(solution)))
            {
                excluded.Add(solution);
                continue;
            }

            await ReadSolutionAsync(tree, blobs, solution, globs, excluded, problems, ct).ConfigureAwait(false);
        }
    }

    // One solution: its text through the blob read — a link where a
    // solution is expected is the read's refusal — then its listed
    // projects through `SolutionProjects`, which resolves each path
    // against the solution's own directory and refuses one that
    // leaves the repository. A solution that will not read whole is
    // one problem; so is each project it lists that the tree does not
    // carry as a blob — except a project an exclude glob matches,
    // which is skipped, blob or not, and joins the excluded list
    // instead (plan ruling "Excluded projects").
    private static async Task ReadSolutionAsync(
        HeadTree tree,
        HeadBlobs blobs,
        string solution,
        List<ExcludeGlob> globs,
        ExcludedPaths excluded,
        ProblemLog problems,
        CancellationToken ct)
    {
        BlobText text = await blobs.ReadAsync(solution, ct).ConfigureAwait(false);
        if (text.Problem is { } problem)
        {
            problems.Add(problem);
            return;
        }

        SolutionProjectsResult listed = Listed(solution, text.Text!);
        if (listed.IsRefused)
        {
            problems.Add(listed.Problem!);
            return;
        }

        foreach (string project in listed.Projects)
        {
            if (globs.Exists(glob => glob.Matches(project)))
            {
                excluded.Add(project);
                continue;
            }

            if (!tree.HasBlob(project))
            {
                problems.Add($"{RepositoryText.Quoted(solution)}: lists '{RepositoryText.Quoted(project)}', which is not a blob in the repository");
            }
        }
    }

    // The solution's listed projects: unreadable XML is the reader's
    // own refusal naming the solution, carried as one problem like
    // every other — never an exception that escapes the walk.
    private static SolutionProjectsResult Listed(string solution, string text)
    {
        try
        {
            return SolutionProjects.ListedIn(solution, text);
        }
        catch (TfmUnreadableException ex)
        {
            return SolutionProjectsResult.Refused(ex.Message);
        }
    }

    // The SYV-TFM problems of one run, capped: a tree of mis-cased
    // build files owes one problem per project per file, and a
    // hostile one could else swamp the report. The log holds at most
    // `MaxProblems` problems; whatever arrives past the cap, or sits
    // in the projects the walk stopped reading, is one closing line.
    private sealed class ProblemLog
    {
        private readonly List<string> _problems = [];

        private bool _withheld;

        public bool Full => _problems.Count >= MaxProblems;

        public void Add(string problem)
        {
            if (Full)
            {
                _withheld = true;
                return;
            }

            _problems.Add(problem);
        }

        // The walk stopped because the log was full: problems may sit
        // in the projects it did not read.
        public void WithheldMore() => _withheld = true;

        public IReadOnlyList<string> ToList()
            => _withheld ? [.. _problems, "more problems not listed"] : _problems;
    }

    // The imports one project's evaluated-files walk has followed,
    // chains and literals together, capped at `MaxFollowedImports`
    // (review 971, m2): a follow is counted when the walk takes it,
    // before the resolution answers — a repeat whose target the
    // visited set dedupes still cost the walk its look, so it counts
    // like any other — and one that finds the log full is never
    // skipped silently: the caller refuses it in the follow family's
    // wording. Like `ProblemLog`, the count is the whole state, and
    // one fresh log rides each project's walk beside its visited set.
    private sealed class FollowedImports
    {
        private int _followed;

        // Whether one more import joins the walk: false past the cap,
        // and the count is taken only when the answer is true.
        public bool Take()
        {
            if (_followed >= MaxFollowedImports)
            {
                return false;
            }

            _followed++;
            return true;
        }
    }

    // The excluded paths of one run, capped in count and in length
    // (review 967 M1): both walks feed this one accumulator, and it
    // holds at most `MaxExcluded` distinct paths, each cut to the
    // quoted cap as it enters — the cap is taken here, at collection,
    // not at print, because the list lives for the whole run and the
    // print-side cap alone would still hold every near-megabyte path
    // the solution text cap allows; here, like every other repository
    // value that reaches a message, the path is a bounded piece from
    // the start. Whatever arrives past the count cap is neither
    // stored nor counted, like `ProblemLog`'s cap: an exact count of
    // distinct arrivals would need the set of every one of them, the
    // unbounded memory the cap exists to refuse, so the accumulator
    // carries a flag and the report's closing line says more was
    // withheld, not how many.
    private sealed class ExcludedPaths
    {
        private readonly HashSet<string> _paths = [with(StringComparer.Ordinal)];

        public bool Withheld { get; private set; }

        // One arrival: a path both walks exclude — a tracked project
        // a solution also lists — arrives twice and is stored once,
        // for a repeat of a stored path consumes nothing, not even
        // past the cap; a distinct path that finds the list full sets
        // the flag and is let go. Distinct is after the cut: two raw
        // paths that share their first cut-length characters are one
        // entry, for the list carries only the cut form. The flag is
        // exact in both directions: it is set only by a path the list
        // will never carry, and while it stays unset every distinct
        // arrival was stored — the set never gives a path up.
        public void Add(string path)
        {
            string quoted = RepositoryText.Quoted(path);
            if (_paths.Contains(quoted))
            {
                return;
            }

            if (_paths.Count >= MaxExcluded)
            {
                Withheld = true;
                return;
            }

            _paths.Add(quoted);
        }

        // The answer's excluded list, in ordinal order.
        public IReadOnlyList<string> ToList()
        {
            List<string> paths = [.. _paths];
            paths.Sort(StringComparer.Ordinal);
            return paths;
        }
    }

    // The blob reads of one head walk, cached by path where a blob can
    // be shared between projects: a `Directory.Build.props`,
    // `Directory.Build.targets`, `Directory.Build.rsp` or
    // `Directory.Packages.props` several projects read is read once,
    // its refusal included, and the check verdict of its text is
    // computed once and cached beside it (`VerdictAsync` below,
    // review 1.4-r15, item 3). Anything else — a project's own text,
    // its `obj/` and user files, the solutions — is read each time it
    // is asked for here, the flatten walks keeping their own cache of
    // the files they follow per project (`PropsChain.Walk`, review
    // r34 m2) in front of this, for no other project reads it, and
    // caching it in this run-wide cache would hold every project's
    // text for the whole walk (review 1.4, item 4: a hostile head of
    // many projects must meet the read's own refusals, not the walk's
    // memory). Every read goes through one `git cat-file --batch`
    // process for the run (`GitObjectBatch`, issue #934), started
    // lazily on the first read and disposed at the walk's end, under
    // the same per-blob `SafeXml` cap a one-shot read was — the cap
    // counts characters once parsed, and on bytes it is the stricter
    // side, so no text that fits it overflows the reader — and under
    // the run's total byte cap (`MaxBatchBytes`), past which the batch
    // fails closed. Every read is awaited serially by the walks (the
    // solutions', then the projects', one project's files before the
    // next project's), which is the strict request order the batch
    // answers in. A read that fails is the refusal that names the
    // path, never an exception the walk does not answer for — the
    // batch's own break included, which refuses every later read the
    // same way instead of respawning git per blob. Internal — not
    // private — so the tests read it by name (review 1.4, Q4b).
    internal sealed class HeadBlobs(string root, HeadTree tree) : IDisposable
    {
        private readonly Dictionary<string, BlobText> _cache = [with(StringComparer.Ordinal)];

        // The check verdicts of the shared files, cached beside their
        // texts: the parse a verdict costs — `MsBuildFile.Read` over up
        // to `SafeXml.MaxTextLength` of text — runs once however many
        // projects read the file (review 1.4-r15, item 3). Shared
        // paths alone are ever asked for here.
        private readonly Dictionary<string, SharedVerdict> _verdicts = [with(StringComparer.Ordinal)];

        // The run's one batched blob reader, started lazily on the
        // first read (`Batch` below), or the refusal its start answered
        // with, cached so a failed start is refused again on every
        // later read — fail closed, never one git spawn per blob.
        private GitObjectBatch? _batch;

        private string? _batchFailure;

        // The cap of the total payload bytes the run's batch may serve,
        // judged against the caps the walk itself holds (issue #1047).
        // The per-blob cap is `SafeXml.MaxTextLength`, 1 MiB on bytes —
        // the stricter byte side of the million-character text cap —
        // so no single answer passes it. The worst a hostile head can
        // make the batch serve is one cap-sized blob per read: the
        // reads are held by the walk's own ceilings, the 10,000 tracked
        // projects of `MaxProjects` and the 10,000 followed imports per
        // project of `MaxFollowedImports` with the visited sets holding
        // the repeats, so the honest outer edge is ten thousand
        // project-sized reads of a few KiB each (csproj, the obj and
        // user files around one) plus the shared cached files — on the
        // order of a hundred MiB — while the hostile worst case, one
        // full-cap MiB per project, is 10,000 × 1 MiB ≈ 9.77 GiB.
        // 1 GiB (1024³ bytes) sits an order of magnitude over the
        // honest edge and an order of magnitude under the worst case:
        // an honest tree passes whole and the per-file MiB ×
        // ten-thousand worst case cannot pass. It is also 16× the
        // sibling artifact caps (`TreeListingRules.ListingCapBytes`,
        // `MirrorSources.MaxBytes`), the same far-past-honest-yet-
        // bounded scale those name. Past the cap the read is refused,
        // fail closed: the batch answers no further read, and the
        // walk's problem log carries the refusal it names.
        private const long MaxBatchBytes = 1024L * 1024 * 1024;

        // The equal-moniker exemption's state of one run (issue #993):
        // the tree and the blob reads it asks through are this cache's
        // own, so the rules ride beside them — created on the first
        // write a walk meets, consulted by the evaluated-files walk and
        // the projects read for every one of them after.
        private CrossProjectWriteRules? _rules;

        public async Task<BlobText> ReadAsync(string path, CancellationToken ct)
        {
            if (!Shared(path))
            {
                return await ReadUncachedAsync(path, ct).ConfigureAwait(false);
            }

            if (_cache.TryGetValue(path, out BlobText cached))
            {
                return cached;
            }

            BlobText read = await ReadUncachedAsync(path, ct).ConfigureAwait(false);
            _cache[path] = read;
            return read;
        }

        // Whether a path is a build file several projects may read: one
        // of the four names MSBuild imports around every project under
        // its directory, the only blobs a second project can ask for.
        // Internal — not private — so the walk's check answers it
        // before it asks for a verdict.
        internal static bool Shared(string path)
        {
            return HeadTree.FileName(path)
                is "Directory.Build.props"
                or "Directory.Build.targets"
                or "Directory.Build.rsp"
                or "Directory.Packages.props";
        }

        // The crossing task's allowlist contract (issue #993, ruling
        // 2026-10-30), one state for the whole run: both walks reach it
        // through the blob reads they already share, and it caches every
        // project's flattened evaluated file set and every target's
        // declaration beside them. Created on the first write a walk
        // meets — no head without a write pays for it. The project
        // rides with the write: the contract judges a `$(Name)` entry
        // against that project's own set — the props chain, the project
        // and the evaluated files — which the contract reads and caches
        // itself.
        internal CrossProjectWriteRules Rules => RulesOf();

        // The rules themselves, created on the first ask: the same lazy
        // creation as ever — a head without a write pays for nothing —
        // and the same non-atomic one: a race may build two, and the
        // field keeps the last.
        private CrossProjectWriteRules RulesOf()
        {
            _rules ??= new CrossProjectWriteRules(tree, this);
            return _rules;
        }

        // The check verdict of one shared file, from the caller's own
        // check over the cached text: computed on the first ask and
        // cached beside the text, so the shared names are parsed and
        // checked once (review 1.4-r15, item 3). The caller has read
        // the file whole already — a refused text never comes here and
        // is never cached as a verdict.
        public async Task<SharedVerdict> VerdictAsync(
            string path,
            Func<string, string, SharedVerdict> check,
            CancellationToken ct)
        {
            if (_verdicts.TryGetValue(path, out SharedVerdict cached))
            {
                return cached;
            }

            BlobText text = await ReadAsync(path, ct).ConfigureAwait(false);
            if (text.Text is not { } body)
            {
                return default;
            }

            SharedVerdict verdict = check(path, body);
            _verdicts[path] = verdict;
            return verdict;
        }

        private async Task<BlobText> ReadUncachedAsync(string path, CancellationToken ct)
        {
            if (tree.Entry(path) is not { } entry)
            {
                return BlobText.Refused($"{RepositoryText.Quoted(path)}: no such path in the head tree");
            }

            try
            {
                // The entry is judged before the batch is asked to serve
                // it: the pre-git refusal a gitlink, a symbolic link, a
                // non-blob or an unknown size earns
                // (GitObjects.EnsureBlobReadable, the same words the batch
                // answers again inside) costs no git start — the batch
                // starts lazily, only for an entry that passes the
                // judgment, and a bare root that cannot start git never
                // masks the refusal the entry itself earned.
                GitObjects.EnsureBlobReadable(entry, SafeXml.MaxTextLength);
                string text = await Batch().ReadBlobTextAsync(entry, ct).ConfigureAwait(false);
                return BlobText.Read(text);
            }
            catch (GitReadException ex)
            {
                // A symlink or gitlink where a file is expected, a
                // non-blob, an oversize blob, the batch's own break past
                // its budget or its end: the read's own refusal, turned
                // into one problem by the caller that knows the project
                // it belongs to.
                return BlobText.Refused(ex.Message);
            }
        }

        // The run's batch, started lazily on the first blob read that passes the entry's pre-git judgment
        // (ReadUncachedAsync above) and shared by every read after it — one
        // git for the walk (#934). The caps are the walk's own: the per-blob cap of `SafeXml`, the same
        // one-shot reads answered under, and the run's total byte budget above. A start that fails is
        // cached as the refusal it answered with, and every later read is refused with it — fail closed,
        // never a retry, so a start failure cannot decay into one git spawn per blob. The reads are
        // awaited serially by both walks, which is the strict order the batch answers its requests in.
        private GitObjectBatch Batch()
        {
            if (_batch is { } live)
            {
                return live;
            }

            if (_batchFailure is { } refused)
            {
                throw new GitReadException(refused);
            }

            try
            {
                GitObjectBatch started = new(root, SafeXml.MaxTextLength, MaxBatchBytes);
                _batch = started;
                return started;
            }
            catch (GitReadException ex)
            {
                _batchFailure = ex.Message;
                throw;
            }
        }

        // The walk's end: the batch's git dies with the run. A read after a dispose throws
        // ObjectDisposedException — unreachable by construction, for the walk disposes in finally.
        public void Dispose() => _batch?.Dispose();
    }

    // The verdict of one evaluated file's check, computed from the
    // file's text alone (`CheckSharedFile` above): whether the text
    // mentions the property in a position that may decide the value
    // (issue #971), the first offender it carries as the fragment the
    // per-project problems prefix with the project's name, and the
    // recognized imports the walk follows — the chain idioms (issue
    // #966) and the literal imports (issue #971). The parse the
    // verdict was computed from rides beside it (issue #993): the
    // crossing tasks it collected are refused by the walk, whose
    // contract asks the head's other projects and judges each against
    // the project's own flattened evaluated file set —
    // null for a response file, whose lines are not XML, and for a
    // file that will not parse, whose own refusal has answered.
    // Cached beside the shared files' texts in `HeadBlobs` (review
    // 1.4-r15, item 3). Internal — not private — to answer
    // `HeadBlobs.VerdictAsync`'s own accessibility, as `BlobText`
    // below.
    internal readonly record struct SharedVerdict(
        bool MentionsTargetFramework,
        string? Offender,
        IReadOnlyList<FollowedImport> ChainImports,
        IReadOnlyList<FollowedImport> LiteralImports,
        MsBuildDocument? Document = null);

    // One recognized import of an evaluated file (issues #966 and
    // #971) in the one shape the walk follows it in: the line the
    // import sits at, the name its refusal names — the chain idiom's
    // name (issue #966), the literal path's `Project` value as written
    // (issue #971) — the rest its resolution walks — the chain idiom's
    // name again, the literal path's rest — and the kind that says
    // which of the two it is. Text alone, no resolved path: the walk
    // that follows it resolves the name against the tree from the file
    // it read, which is each project's own question.
    internal readonly record struct FollowedImport(int Line, string Name, string Rest, ImportKind Kind);

    // The two kinds of import the walk follows: the chain idiom (issue
    // #966), whose name is looked for in the directories above the
    // importing file, and the literal path (issue #971), whose rest is
    // resolved against the importing file's own directory.
    internal enum ImportKind
    {
        Chain,
        Literal,
    }

    // One blob read: its text, or the refusal that withheld it. `None`
    // is the absent pair — no file, no refusal — the no-props case.
    // Internal — not private — to answer `HeadBlobs.ReadAsync`'s own
    // accessibility (review 1.4, Q4b).
    internal readonly record struct BlobText(string? Text, string? Problem)
    {
        public static BlobText Read(string text) => new(text, Problem: null);

        public static BlobText Refused(string problem) => new(Text: null, Problem: problem);

        public static BlobText None { get; } = new(Text: null, Problem: null);
    }

    // What one argument of a response-file line is: clean, an include
    // of a response file the gate does not read, a property switch
    // that names a watched name (`Watched`), or a shape the gate
    // cannot read the way the build does and refuses (`WontParse`).
    private enum ResponseArgument
    {
        Clean,
        Include,
        Watched,
        WontParse,
    }

    // One exclude glob of `deps.tfm.excludeProjects` (plan ruling
    // "Excluded projects"), matched against the tree's `/`-separated
    // paths: `**` matches any number of whole segments, `*` any run
    // within one segment, `?` one character, everything ordinal. No
    // regex is built from the glob — the match is a memoised walk over
    // the two segment lists, and the segment match is one pass with a
    // single saved star, so no pattern can make the matcher rewind
    // more than the path is long. Internal, not private: the small
    // tests reach the matcher directly.
    internal sealed class ExcludeGlob(string pattern)
    {
        private readonly string[] _segments = pattern.Split('/');

        // The matcher's scratch, reused across the calls of one walk
        // (review 967 m1): the walks are sequential and the glob
        // instances shared, so one glob never answers two paths at
        // once, and every call reuses one table — the starts of the
        // path's segments and one DP row per pattern segment — grown
        // only when a longer path first arrives. The per-call arrays
        // the match once allocated ran over every listed project of
        // every solution; the answers never change, for the rows are
        // cleared over exactly the range one call walks.
        private int[] _starts = [];

        private sbyte[][] _rows = [];

        public bool Matches(string path)
        {
            int count = Prepare(path);
            return Matches(0, 0, path, count) is 1;
        }

        // The path's segments — start offsets into the text, not a
        // split, so no string per segment — and the DP's rows,
        // cleared over the range this call walks: whatever a longer
        // path left an earlier call is wiped first.
        private int Prepare(string path)
        {
            int count = Counted(path);
            if (_rows.Length is 0 || _rows[0].Length < count + 1)
            {
                int capacity = Math.Max(count + 1, _rows.Length is 0 ? 0 : _rows[0].Length * 2);
                _starts = new int[capacity];
                _rows = new sbyte[_segments.Length + 1][];
                for (int p = 0; p <= _segments.Length; p++)
                {
                    _rows[p] = new sbyte[capacity];
                }
            }

            _starts[0] = 0;
            int next = 1;
            for (int i = 0; i < path.Length; i++)
            {
                if (path[i] is '/')
                {
                    _starts[next++] = i + 1;
                }
            }

            for (int p = 0; p <= _segments.Length; p++)
            {
                Array.Clear(_rows[p], 0, count + 1);
            }

            return count;
        }

        private static int Counted(string path)
        {
            int count = 1;
            foreach (char c in path)
            {
                if (c is '/')
                {
                    count++;
                }
            }

            return count;
        }

        // 0 not answered yet, 1 a match, -1 none: every state is
        // answered once, so the walk costs one visit per pattern and
        // path segment.
        private sbyte Matches(int p, int t, string path, int count)
        {
            if (_rows[p][t] is not 0)
            {
                return _rows[p][t];
            }

            sbyte result = -1;
            if (p == _segments.Length)
            {
                result = t == count ? (sbyte)1 : (sbyte)-1;
            }
            else if (_segments[p] is "**")
            {
                // `**` matches any number of segments, zero included:
                // it ends here, or eats one more segment and stays.
                result = AsAnswer(
                    Matches(p + 1, t, path, count) is 1
                    || (t < count && Matches(p, t + 1, path, count) is 1));
            }
            else if (t < count && Segment(_segments[p], SegmentText(path, t, count)))
            {
                result = Matches(p + 1, t + 1, path, count);
            }

            _rows[p][t] = result;
            return result;
        }

        // One path segment by its start: the text from it to the
        // slash before the next start, the end of the path for the
        // last.
        private ReadOnlySpan<char> SegmentText(string path, int t, int count)
        {
            int start = _starts[t];
            int end = t + 1 < count ? _starts[t + 1] - 1 : path.Length;
            return path.AsSpan(start, end - start);
        }

        private static sbyte AsAnswer(bool matches) => matches ? (sbyte)1 : (sbyte)-1;

        // One pattern segment against one path segment, `*` and `?`
        // only: the one-pass matcher that rewinds to its last star, so
        // each character of the path is visited at most once per star
        // and a segment of stars cannot make it blow up.
        private static bool Segment(string pattern, ReadOnlySpan<char> text)
        {
            int p = 0;
            int t = 0;
            int star = -1;
            int afterStar = 0;
            while (t < text.Length)
            {
                if (p < pattern.Length && (pattern[p] is '?' || pattern[p] == text[t]))
                {
                    p++;
                    t++;
                }
                else if (p < pattern.Length && pattern[p] is '*')
                {
                    star = p++;
                    afterStar = t;
                }
                else if (star >= 0)
                {
                    p = star + 1;
                    t = ++afterStar;
                }
                else
                {
                    return false;
                }
            }

            while (p < pattern.Length && pattern[p] is '*')
            {
                p++;
            }

            return p == pattern.Length;
        }
    }
}
