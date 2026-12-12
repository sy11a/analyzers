using System.Globalization;

namespace Sy11a.Deps.Inputs;

// The props chain of one project (issue #966): the nearest
// `Directory.Build.props`, read through the shared-name blob cache, and
// every file its imports pull in, flattened into ONE `MsBuildDocument`:
// the chain import (`ChainImport`'s one idiom) and the recognized
// literal import (`LiteralImport.ProjectsRestOf`'s shapes, issue #986 —
// the condition narrowed to the one provably-true admission, review r34
// M1: no `Condition`, or exactly `Exists('<the path the Project
// names>')`; every other conditioned import stays an import the
// resolver refuses as before the flatten followed imports at all) — a
// literal
// resolves against the importing file's own directory
// (`HeadTree.ResolvedBlobOf`), and its target is read, parsed and
// flattened the same way, its own imports followed recursively. MSBuild
// evaluates an import in place, so the flattened document's lists hold
// the importing file's elements that stand before the import, then the
// whole spliced file's elements, then the rest; each element keeps its
// own real `Path` and `Line`, and every `Order` is one fresh sequence
// over the flattened evaluation, so the resolver sees the spliced chain
// exactly as MSBuild evaluates it. A followed import — chain or
// literal — does not survive into the flattened document, its content
// standing in its place, while an import neither recognizer answers
// stays an import, refused by the resolver as today. A literal import
// whose rest names no tracked blob is refused when it carries no
// `Condition` — MSBuild errors on importing a file that is not there —
// and stands for no content when its condition is the one admitted:
// exactly `Exists('<the path it names>')`, which the head's tree not
// carrying the file answers false for the head, and a file the head
// does not carry can set no frameworks in it, whatever a worktree
// beside the head carries.
// The LOOKUP flatten (`lookup`, review 1059 G3 — the name lookup set
// of the #993 contract only): beside the provable admission, a
// literal import the evaluated walk's wider admission recognizes
// (`LiteralImport.RestOf`) but whose condition the flatten cannot
// prove is spliced IN PLACE too, its top-level definitions marked
// CONDITIONED — the whole file's application rides the condition the
// gate cannot judge — so the lookup's rule decides each of them, dead
// before the last plain definition, a refusal after it, and its
// in-Target definitions and task `Output`s join the under-`Target`
// set, which refuses whatever the order. The declaration reads stay
// on the narrow admission: a conditioned literal that is not provable
// stays an import there, refused by the resolver as before.
// MSBuild re-evaluates a followed file at EVERY import (ruling #986,
// 2026-10-28): a `shared.props` the props chain imports and the
// project imports again ends the evaluation with the LAST import's
// declaration, so every recognized import that resolves to a tracked
// blob splices that blob's flattened content at ITS place — the same
// file imported twice is spliced twice, the later content winning the
// evaluation exactly as the build's last import does, for a gate that
// must never under-report. The recursion's own stack is the cycle
// guard (`ImportPath` below): a file already on the current import
// path is a cycle of imports MSBuild errors on, and the gate refuses
// it; two different paths to one file is no cycle — the file is
// spliced again wherever a later import names it. Two bounds hold the
// walks, both failing closed as one refusal: the follow cap
// (`HeadProjects.MaxFollowedImports`) counts takes — a re-splice is a
// take like any other — and the element cap
// (`HeadProjects.MaxFlattenedElements`) counts every element every
// level emits, all ten lists together, for the re-splice multiplies
// list growth — a hostile tree makes one file's content stand at many
// places — and the resolver walks the flattened lists linearly. The
// blob text reads stay cached — the shared names for the whole run
// (`HeadBlobs`), the followed targets for the project's walk (`Walk`
// below, review r34 m2) — and the parse per splice re-runs, bounded
// by the element cap. The counts are one
// project's walk state (`Walk` below), shared with the project's own
// flatten (`FlattenedOfAsync`): a recognized import past the cap is one
// refusal, never a silent skip. The project's own file follows its
// literal imports only — a chain import there stays an import the
// resolver refuses as today. A read that refuses is the problem
// returned beside no document; XML that will not read is `SafeXml`'s
// `TfmUnreadableException`, which the caller reports the same way.
internal static class PropsChain
{
    // Reads the props at `propsPath` and follows its chain and its
    // recognized literal imports: the one flattened document, or the
    // problem that withheld it. The walk state is the caller's — one
    // per project, shared with the project's own flatten — while the
    // import path is this entry's own, empty before the props file
    // enters it: the caller spells `new ImportPath()`. `lookup` widens
    // the literal admission to the conditioned splices of review 1059
    // G3 (the class comment); the declaration reads pass false.
    //
    // The same shape flattens the file the walk pulls in: the walk's
    // own text cache (`Walk.FollowedTextAsync` below, review r34 m2)
    // in front of the blob cache, so a file many imports re-splice is
    // read and its git spawn spent once — and flattened: parsed, and
    // its followed imports — chains and literals both, for a file the
    // walk pulls in evaluates its own imports the same way — replaced
    // by the documents they resolve to, spliced in at the import's
    // place. The recursion's own call carries the import path it was
    // given, not a fresh one.
    internal static async Task<PropsChainResult> FlattenedAsync(
        HeadTree tree,
        HeadProjects.HeadBlobs blobs,
        string path,
        Walk walk,
        ImportPath stack,
        bool lookup,
        CancellationToken ct)
    {
        HeadProjects.BlobText text = await walk.FollowedTextAsync(blobs, path, ct).ConfigureAwait(false);
        return text.Problem is { } problem
            ? PropsChainResult.Refused(problem)
            : await FlattenedOfAsync(tree, blobs, path, text.Text!, walk, stack, chainsFollowed: true, lookup, ct).ConfigureAwait(false);
    }

    // The project's own file, flattened the same way as the props chain
    // above it (issue #986): its recognized literal imports are resolved
    // against the project's own directory, followed and spliced in at
    // their place, so the resolver sees the project's evaluation with
    // their content in it. A chain import is not followed here — the
    // project's props chain is the props walk's own flatten above — so
    // one stays an import the resolver refuses as today. The text is
    // the caller's, the project blob it already read, the walk state is
    // the one the props walk used, and the import path is this entry's
    // own, fresh: the caller spells `new ImportPath()` — the props
    // walk's path is closed, and a file it spliced is no cycle of the
    // project's own imports — MSBuild evaluates the import again, and
    // so does this walk. `lookup` widens the literal admission as the
    // props walk's does.
    //
    // One parsed file's flatten, the shape both entries share: the
    // file enters the import path — this recursion's own stack, the
    // cycle guard — for as long as its imports are followed, its
    // recognized imports are followed in document order, and what each
    // resolved to is spliced in at its place. `chainsFollowed` names
    // the context: a file the walk pulls in follows its chain imports
    // too, the project's own file does not.
    internal static async Task<PropsChainResult> FlattenedOfAsync(
        HeadTree tree,
        HeadProjects.HeadBlobs blobs,
        string path,
        string text,
        Walk walk,
        ImportPath stack,
        bool chainsFollowed,
        bool lookup,
        CancellationToken ct)
    {
        stack.Enter(path);
        try
        {
            MsBuildDocument document = MsBuildFile.Read(path, text);
            if (document.InvalidPlaceImports is [{ } invalid, ..])
            {
                // An `Import` under a `Choose` branch is an evaluation
                // error (MSB4067), the file never evaluates, so the
                // flatten refuses whole before following anything —
                // nothing here is judged about a file that does not
                // evaluate (review #1090, M1).
                return PropsChainResult.Refused(invalid.Refusal());
            }

            List<(int At, MsBuildDocument Spliced)> spliced = [];
            string? problem = await FollowImportsAsync(tree, blobs, path, document, walk, stack, spliced, chainsFollowed, lookup, ct).ConfigureAwait(false);
            if (problem is not null)
            {
                return PropsChainResult.Refused(problem);
            }

            Emitter emitter = new(walk);
            SpliceInto(emitter, document, spliced, chainsFollowed, lookup);
            return emitter.Overflow
                ? PropsChainResult.Refused(ElementsCapped())
                : PropsChainResult.Read(emitter.Document());
        }
        finally
        {
            stack.Leave(path);
        }
    }

    // The imports of one parsed file in document order, each followed
    // or left as it stands: the first problem a follow answers is the
    // walk's, and nothing later is read.
    private static async Task<string?> FollowImportsAsync(
        HeadTree tree,
        HeadProjects.HeadBlobs blobs,
        string path,
        MsBuildDocument document,
        Walk walk,
        ImportPath stack,
        List<(int At, MsBuildDocument Spliced)> spliced,
        bool chainsFollowed,
        bool lookup,
        CancellationToken ct)
    {
        foreach (MsBuildImport import in document.Imports)
        {
            string? problem = await FollowOneAsync(tree, blobs, path, import, walk, stack, spliced, chainsFollowed, lookup, ct).ConfigureAwait(false);
            if (problem is not null)
            {
                return problem;
            }
        }

        return null;
    }

    // One import: the chain idiom when this context follows chains,
    // else the projects read's literal shapes
    // (`LiteralImport.ProjectsRestOf` — the condition admission the
    // flatten takes, narrower than the evaluated walk's, review r34
    // M1)
    // — the two are disjoint, for the idiom's `Project` value
    // carries `$(`. In the lookup flatten (`lookup`, review 1059 G3)
    // a literal the evaluated walk's wider admission recognizes
    // (`LiteralImport.RestOf`) but whose condition the flatten cannot
    // prove is followed too, its content spliced with its top-level
    // definitions conditioned. An import none of the three answers is
    // left as it stands, an import the resolver refuses as today.
    private static async Task<string?> FollowOneAsync(
        HeadTree tree,
        HeadProjects.HeadBlobs blobs,
        string path,
        MsBuildImport import,
        Walk walk,
        ImportPath stack,
        List<(int At, MsBuildDocument Spliced)> spliced,
        bool chainsFollowed,
        bool lookup,
        CancellationToken ct)
    {
        if (chainsFollowed && ChainImport.NameOf(import) is { } name)
        {
            return await FollowChainAsync(tree, blobs, path, import, name, walk, stack, spliced, lookup, ct).ConfigureAwait(false);
        }

        if (LiteralImport.ProjectsRestOf(import) is { } rest)
        {
            return await FollowLiteralAsync(tree, blobs, path, import, rest, walk, stack, spliced, conditioned: false, lookup, ct).ConfigureAwait(false);
        }

        return lookup && LiteralImport.RestOf(import) is { } wide
            ? await FollowLiteralAsync(tree, blobs, path, import, wide, walk, stack, spliced, conditioned: true, lookup, ct).ConfigureAwait(false)
            : null;
    }

    // One recognized chain import (issue #966): resolved against the
    // tree from the importing file's own place, the next file of the
    // name above it is flattened the same way and spliced in at the
    // import's place. One past the walk's follow cap is one refusal
    // (`HeadProjects.CappedImportProblem`, the family's one wording,
    // review r34 n5), answered before the resolution like the
    // evaluated walk's; a target no directory above carries is one
    // refusal naming the import's place and the file name it looked
    // for. A target the import path already carries is a cycle of
    // imports MSBuild errors on (`Cycled` below): the chains are
    // strictly upward, so the chain imports alone cannot make one, and
    // a literal import that walks back down to a file above can — a
    // refusal either way, never a splice the build would error on.
    // The followed file's flatten takes the read's own lookup flag
    // (review 1059, G3): the lookup set spans the whole chain under
    // one admission.
    private static async Task<string?> FollowChainAsync(
        HeadTree tree,
        HeadProjects.HeadBlobs blobs,
        string path,
        MsBuildImport import,
        string name,
        Walk walk,
        ImportPath stack,
        List<(int At, MsBuildDocument Spliced)> spliced,
        bool lookup,
        CancellationToken ct)
    {
        if (!walk.Take())
        {
            return HeadProjects.CappedImportProblem(path, import.Line);
        }

        if (tree.NextAncestorOf(name, path) is not { } next)
        {
            return UnresolvableChain(path, import.Line, name);
        }

        if (stack.Carries(next))
        {
            return Cycled(path, import.Line, next);
        }

        PropsChainResult chained = await FlattenedAsync(tree, blobs, next, walk, stack, lookup, ct).ConfigureAwait(false);
        return chained.Problem is { } problem
            ? problem
            : Spliced(spliced, import.Order, chained.Document!);
    }

    // One recognized literal import of one flattened file (issue #986):
    // resolved against the importing file's own directory — a bare
    // relative import resolves there, and the recognizer's
    // `$(MSBuildThisFileDirectory)` token means it — the target is
    // flattened the same way and spliced in at the import's place. One
    // past the walk's follow cap is one refusal
    // (`HeadProjects.CappedImportProblem`, the family's one wording,
    // review r34 n5), answered before the resolution like the
    // evaluated walk's. A target the tree does not carry is refused
    // when the import carries no `Condition` and stands for no content
    // when it does — the only condition the projects read admits is
    // `Exists('<the path the import names>')`, and the tree not
    // carrying the file answers it false for the head (the class
    // comment above). A target the import path already carries is a
    // cycle of imports MSBuild errors on (`Cycled` below); one it does
    // not is spliced again however many times this walk has already
    // spliced it, for MSBuild re-evaluates the file at every import,
    // and the last import's content wins — the flatten does the same,
    // and never under-reports. `conditioned` marks the splice of a
    // condition the flatten cannot prove (review 1059, G3): the
    // followed document's top-level definitions ride in conditioned,
    // the lookup's rule deciding them.
    private static async Task<string?> FollowLiteralAsync(
        HeadTree tree,
        HeadProjects.HeadBlobs blobs,
        string path,
        MsBuildImport import,
        string rest,
        Walk walk,
        ImportPath stack,
        List<(int At, MsBuildDocument Spliced)> spliced,
        bool conditioned,
        bool lookup,
        CancellationToken ct)
    {
        if (!walk.Take())
        {
            return HeadProjects.CappedImportProblem(path, import.Line);
        }

        if (tree.ResolvedBlobOf(rest, path) is not { } target)
        {
            return import.Condition is null ? Untracked(path, import) : null;
        }

        if (stack.Carries(target))
        {
            return Cycled(path, import.Line, target);
        }

        PropsChainResult followed = await FlattenedAsync(tree, blobs, target, walk, stack, lookup, ct).ConfigureAwait(false);
        return followed.Problem is { } problem
            ? problem
            : Spliced(spliced, import.Order, conditioned ? ConditionedDocument(followed.Document!) : followed.Document!);
    }

    // One followed document spliced under a condition the flatten
    // cannot prove (review 1059, G3): every top-level definition of
    // the document is marked conditioned — the whole file's
    // application rides the condition the gate cannot judge — so the
    // lookup's rule decides each of them, dead before the last plain
    // definition of its name, a refusal after it. The in-Target
    // definitions and the task `Output`s the document carries need no
    // mark: they join the under-`Target` set, which refuses whatever
    // the order. The lists beside the definitions pass untouched.
    private static MsBuildDocument ConditionedDocument(MsBuildDocument document)
        => document with { Properties = [.. document.Properties.Select(static property => property with { Conditioned = true })] };

    // One followed import's flattened document, placed at its import's
    // order; the null is the caller's "no problem".
    private static string? Spliced(List<(int At, MsBuildDocument Spliced)> spliced, int at, MsBuildDocument document)
    {
        spliced.Add((at, document));
        return null;
    }

    // The problem of a chain import the tree does not answer, naming
    // the import's place and the file name it looked for. One source
    // for both walks that follow the chain (issue #976, review r21
    // nit 5): the evaluated-files walk prefixes the project and calls
    // here (`HeadProjects.ImportRefusal`), the mirror of
    // `HeadProjects.CappedImportProblem`, the cap's one wording this
    // walk calls (review r34, n5), so the two messages cannot drift
    // apart. Internal — not private — for that call.
    internal static string UnresolvableChain(string file, int line, string name)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"the Import at {RepositoryText.Quoted(file)}:{line} chains to {RepositoryText.Quoted(name)}, which no directory above carries");
    }

    // The problem of a recognized literal import with no `Condition`
    // whose rest names no tracked blob (issue #986): MSBuild errors on
    // importing a file that is not there, so the walk refuses naming
    // the import's place and the path it named, like the
    // evaluated-files walk's own refusal of one.
    private static string Untracked(string path, MsBuildImport import)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"the Import at {RepositoryText.Quoted(path)}:{import.Line} names {RepositoryText.Quoted(import.Project ?? string.Empty)}, which is not a blob in the repository");
    }

    // The problem of a recognized import whose target the current
    // import path already carries (ruling #986, 2026-10-28): a cycle of
    // imports, which MSBuild errors on and the gate refuses naming the
    // import's place and the target it circles back to. Only the
    // recursion's own stack answers here — a file spliced at another
    // import place is no cycle and never this problem.
    private static string Cycled(string path, int line, string target)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"the Import at {RepositoryText.Quoted(path)}:{line} imports {RepositoryText.Quoted(target)}, a cycle of imports MSBuild errors on, so the gate refuses it");
    }

    // The problem of one project's flatten past the element cap (ruling
    // #986, 2026-10-28): the flattened evaluation holds more elements
    // than `HeadProjects.MaxFlattenedElements` allows, all ten lists
    // together, and the gate refuses the document whole — the project's
    // name the caller prefixes — never a silent stop mid-splice.
    private static string ElementsCapped()
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"the flattened evaluation is past the cap of {HeadProjects.MaxFlattenedElements} elements for one project, so the gate reads it no further");
    }

    // Emits one document's flattened evaluation: its own elements
    // merged across the lists by the orders the reader assigned, with
    // each followed import's already-flattened document spliced in at
    // its place — the elements before the import come before the
    // spliced file, the rest after it.
    private static void SpliceInto(
        Emitter emitter,
        MsBuildDocument document,
        IReadOnlyList<(int At, MsBuildDocument Spliced)> spliced,
        bool chainsFollowed,
        bool lookup)
    {
        List<IOrderedList> lists = ListsOf(document, chainsFollowed, lookup);
        int splicedAt = 0;
        while (true)
        {
            IOrderedList? next = NextList(lists);
            if (splicedAt < spliced.Count && (next is null || spliced[splicedAt].At < next.Order))
            {
                EmitFlattened(emitter, spliced[splicedAt].Spliced, lookup);
                splicedAt++;
                continue;
            }

            if (next is null)
            {
                return;
            }

            next.TakeInto(emitter);
        }
    }

    // Emits one already-flattened document's elements in the
    // evaluation order its own splice assigned them, renumbered into
    // the outer sequence as they are taken. Its imports are the
    // survivors of the flatten that built it — built with chains
    // followed and the same lookup flag — so the filter below passes
    // them all.
    private static void EmitFlattened(Emitter emitter, MsBuildDocument flattened, bool lookup)
    {
        List<IOrderedList> lists = ListsOf(flattened, chainsFollowed: true, lookup);
        while (NextList(lists) is { } next)
        {
            next.TakeInto(emitter);
        }
    }

    // The not-yet-exhausted list whose next element stands first in the
    // evaluation order; null when every list is exhausted. A tie keeps
    // the lists' order, so the emission is deterministic.
    private static IOrderedList? NextList(IReadOnlyList<IOrderedList> lists)
    {
        IOrderedList? first = null;
        foreach (IOrderedList list in lists)
        {
            if (!list.Done && (first is null || list.Order < first.Order))
            {
                first = list;
            }
        }

        return first;
    }

    // The eleven lists of one document under the cursor: the nine that
    // carry an `Order` by that order — and the two that carry none, the
    // SDK names and the under-`Target` property definitions (review
    // r40, M2) — by their place in the list, the document order they
    // were collected in, the definitions a name lookup answers, not an
    // order the flatten must keep. An import this context consumed is
    // not one of the
    // imports here — its content is spliced in at its place instead —
    // while a chain import the project's own file carries, the one
    // context that does not follow it, stays. In the lookup flatten a
    // literal the evaluated walk's wider admission recognizes is
    // consumed the same way, its conditioned splice standing in its
    // place (review 1059, G3). The crossing tasks (issue
    // #993) ride their own ordered list like the strays, and so do the
    // R-d metadata strays and the R-f code tasks and Exec commands.
    private static List<IOrderedList> ListsOf(MsBuildDocument document, bool chainsFollowed, bool lookup)
    {
        return
        [
            Ordered(document.TargetFrameworks, static (list, at) => list[at].Order, static (emitter, element) => emitter.AddFramework(element)),
            Ordered(document.StrayTargetFrameworks, static (list, at) => list[at].Order, static (emitter, element) => emitter.AddStrayFramework(element)),
            Ordered(document.Properties, static (list, at) => list[at].Order, static (emitter, property) => emitter.AddProperty(property)),
            Ordered(document.StrayProperties, static (list, at) => list[at].Order, static (emitter, property) => emitter.AddStrayProperty(property)),
            Ordered([.. document.Imports.Where(import => !Followed(import, chainsFollowed, lookup))], static (list, at) => list[at].Order, static (emitter, import) => emitter.AddImport(import)),
            Ordered(document.CrossProjectWrites, static (list, at) => list[at].Order, static (emitter, write) => emitter.AddCrossProjectWrite(write)),
            Ordered(document.StrayItemMetadata, static (list, at) => list[at].Order, static (emitter, stray) => emitter.AddItemMetadataStray(stray)),
            Ordered(document.CodeTasks, static (list, at) => list[at].Order, static (emitter, task) => emitter.AddCodeTask(task)),
            Ordered(document.Execs, static (list, at) => list[at].Order, static (emitter, exec) => emitter.AddExec(exec)),
            Ordered(document.Sdks, static (_, at) => at, static (emitter, sdk) => emitter.AddSdk(sdk)),
            Ordered(document.TargetProperties, static (_, at) => at, static (emitter, property) => emitter.AddTargetProperty(property)),
        ];
    }

    // Whether this context consumed the import: a literal the
    // projects read recognizes (`LiteralImport.ProjectsRestOf`, the
    // same admission `FollowOneAsync` follows under) always —
    // followed, refused as a cycle or left untracked, it never
    // survives into the flattened document — and a chain import where
    // chains are followed. In the lookup flatten, a literal the
    // evaluated walk's wider admission recognizes is consumed too
    // (review 1059, G3).
    private static bool Followed(MsBuildImport import, bool chainsFollowed, bool lookup)
    {
        return LiteralImport.ProjectsRestOf(import) is not null
            || (chainsFollowed && ChainImport.NameOf(import) is not null)
            || (lookup && LiteralImport.RestOf(import) is not null);
    }

    private static OrderedList<T> Ordered<T>(
        IReadOnlyList<T> list,
        Func<IReadOnlyList<T>, int, int> orderAt,
        Action<Emitter, T> add)
        => new(list, orderAt, add);

    // One list of a document under the cursor of the splice walk: the
    // next element not yet emitted and where it stands in the
    // evaluation order.
    private interface IOrderedList
    {
        bool Done { get; }

        int Order { get; }

        void TakeInto(Emitter emitter);
    }

    private sealed class OrderedList<T>(
        IReadOnlyList<T> list,
        Func<IReadOnlyList<T>, int, int> orderAt,
        Action<Emitter, T> add) : IOrderedList
    {
        private int _at;

        public bool Done => _at >= list.Count;

        public int Order => orderAt(list, _at);

        public void TakeInto(Emitter emitter) => add(emitter, list[_at++]);
    }

    // Receives the elements of the flattened evaluation in order and
    // numbers them: every element is re-emitted with a fresh sequential
    // `Order` — one evaluation order over the whole chain — keeping its
    // own real `Path` and `Line`. The SDK names carry no order and pass
    // through as they arrive. Every add takes one element of the
    // walk's budget (`Walk.TakeElement`): past the cap the emitter
    // stops storing and carries the flag the caller turns into the one
    // refusal (`ElementsCapped`), for the document it was building is
    // refused whole and never read.
    private sealed class Emitter(Walk walk)
    {
        private int _order;

        public bool Overflow { get; private set; }

        public List<MsBuildTargetFramework> TargetFrameworks { get; } = [];

        public List<MsBuildTargetFramework> StrayTargetFrameworks { get; } = [];

        public List<MsBuildProperty> Properties { get; } = [];

        public List<MsBuildProperty> StrayProperties { get; } = [];

        public List<MsBuildImport> Imports { get; } = [];

        public List<MsBuildCrossProjectWrite> CrossProjectWrites { get; } = [];

        public List<MsBuildProperty> StrayItemMetadata { get; } = [];

        public List<MsBuildCodeTask> CodeTasks { get; } = [];

        public List<MsBuildExec> Execs { get; } = [];

        public List<MsBuildSdk> Sdks { get; } = [];

        public List<MsBuildProperty> TargetProperties { get; } = [];

        public void AddFramework(MsBuildTargetFramework element)
        {
            if (!TakePlace())
            {
                return;
            }

            TargetFrameworks.Add(element with { Order = Next() });
        }

        public void AddStrayFramework(MsBuildTargetFramework element)
        {
            if (!TakePlace())
            {
                return;
            }

            StrayTargetFrameworks.Add(element with { Order = Next() });
        }

        public void AddProperty(MsBuildProperty property)
        {
            if (!TakePlace())
            {
                return;
            }

            Properties.Add(property with { Order = Next() });
        }

        public void AddStrayProperty(MsBuildProperty property)
        {
            if (!TakePlace())
            {
                return;
            }

            StrayProperties.Add(property with { Order = Next() });
        }

        public void AddImport(MsBuildImport import)
        {
            if (!TakePlace())
            {
                return;
            }

            Imports.Add(import with { Order = Next() });
        }

        public void AddCrossProjectWrite(MsBuildCrossProjectWrite write)
        {
            if (!TakePlace())
            {
                return;
            }

            CrossProjectWrites.Add(write with { Order = Next() });
        }

        public void AddItemMetadataStray(MsBuildProperty stray)
        {
            if (!TakePlace())
            {
                return;
            }

            StrayItemMetadata.Add(stray with { Order = Next() });
        }

        public void AddCodeTask(MsBuildCodeTask task)
        {
            if (!TakePlace())
            {
                return;
            }

            CodeTasks.Add(task with { Order = Next() });
        }

        public void AddExec(MsBuildExec exec)
        {
            if (!TakePlace())
            {
                return;
            }

            Execs.Add(exec with { Order = Next() });
        }

        public void AddSdk(MsBuildSdk sdk)
        {
            if (!TakePlace())
            {
                return;
            }

            Sdks.Add(sdk);
        }

        // An under-`Target` property definition (review r40, M2) rides
        // through the splice as it arrived — its own `Path` kept, its
        // `Order` left as its source parse numbered it, for the list
        // answers a name lookup, not an order the flatten must keep.
        public void AddTargetProperty(MsBuildProperty property)
        {
            if (!TakePlace())
            {
                return;
            }

            TargetProperties.Add(property);
        }

        // One element of the walk's budget: taken while the cap holds,
        // refused once past it, and the refusal latches — the elements
        // after the cap cost nothing, for the document is already
        // refused, and the walk's own count never rises past the cap
        // it refuses at.
        private bool TakePlace()
        {
            bool taken = walk.TakeElement();
            Overflow |= !taken;
            return taken;
        }

        private int Next() => ++_order;

        // No invalid-place import ever reaches the emitter: the file
        // carrying one is refused before anything of it is emitted
        // (`FlattenedOfAsync`), so the flattened document carries an
        // empty list.
        public MsBuildDocument Document()
            => new(TargetFrameworks, StrayTargetFrameworks, Properties, StrayProperties, Imports, [], Sdks, CrossProjectWrites, TargetProperties, StrayItemMetadata, CodeTasks, Execs);
    }

    // The recursion's own stack, the cycle guard of one flatten
    // (ruling #986, 2026-10-28): every file the recursion has entered
    // and not left, the root file first. A follow whose target the
    // stack carries is a cycle of imports MSBuild errors on, and the
    // gate refuses it; a file the stack has left — a sibling's target,
    // an earlier import's — is spliced again wherever a later import
    // names it, exactly as MSBuild re-evaluates it. The set is exact
    // for the stack's semantics, for no file can enter it twice: the
    // second entry is the cycle the guard refuses.
    //
    // Internal — not private — for the callers of the two flattens
    // above spell the fresh stack their own entry starts from
    // (`new ImportPath()`), and the recursion's own calls carry the
    // stack they were given.
    internal sealed class ImportPath
    {
        private readonly HashSet<string> _entered = [with(StringComparer.Ordinal)];

        public bool Carries(string file) => _entered.Contains(file);

        public void Enter(string file) => _ = _entered.Add(file);

        public void Leave(string file) => _ = _entered.Remove(file);
    }

    // The state one project's flatten walks share (issue #986): the
    // props chain first, the project's own file after it, in MSBuild's
    // evaluation order. The cycle guard is not here — it is the
    // recursion's own stack (`ImportPath`), fresh per entry — for the
    // same file at two import places is MSBuild's re-evaluation, not a
    // cycle, and splices twice. What stays are the two counts, both
    // failing closed as one refusal: the followed-import count caps
    // the takes, chains and literals together, at the same number the
    // evaluated-files walk carries
    // (`HeadProjects.MaxFollowedImports`) — every resolving import is
    // a blob read, and one hostile file — an import whose target
    // imports the next, a thousand deep — could else spend the whole
    // project's budget alone; the element count caps what the flattens
    // emit, all ten lists together, at
    // `HeadProjects.MaxFlattenedElements` — the re-splice multiplies
    // list growth, one file's content standing at many places, and the
    // resolver walks the flattened lists linearly. Beside the counts
    // sits the text cache of the files this project's walks have
    // followed (review r34, m2), keyed by path: MSBuild re-evaluates
    // a followed file at every import and the re-splice re-parses it,
    // but the re-READ is a git spawn — the cache reads each distinct
    // followed file once per project walk, the text or its refusal
    // stored exactly as read, and is discarded with the walk when the
    // project is answered for, unlike `HeadBlobs`' run-wide cache of
    // the shared names. Internal — not
    // private — for the caller owns one walk per project and hands it
    // to both entries.
    internal sealed class Walk
    {
        private int _followed;

        private int _elements;

        private readonly Dictionary<string, HeadProjects.BlobText> _followedTexts = [with(StringComparer.Ordinal)];

        // One followed file's text, read once per project walk: the
        // first ask reads through the blob cache and stores, and every
        // re-splice of the same file takes the stored text — the
        // ruling's re-SPLICE stands, only the re-READ goes (review
        // r34, m2). A refused read is stored as refused: the tree does
        // not change under the walk, so the second ask answers the
        // same refusal.
        public async Task<HeadProjects.BlobText> FollowedTextAsync(HeadProjects.HeadBlobs blobs, string path, CancellationToken ct)
        {
            if (_followedTexts.TryGetValue(path, out HeadProjects.BlobText cached))
            {
                return cached;
            }

            HeadProjects.BlobText read = await blobs.ReadAsync(path, ct).ConfigureAwait(false);
            _followedTexts[path] = read;
            return read;
        }

        // Whether one more import joins the walk: false past the cap,
        // and the count is taken only when the answer is true — a
        // re-splice of a file already spliced at another import place
        // is a take like any other, for MSBuild re-evaluates the file
        // and so does the walk.
        public bool Take()
        {
            if (_followed >= HeadProjects.MaxFollowedImports)
            {
                return false;
            }

            _followed++;
            return true;
        }

        // Whether one more element joins the flattened evaluation:
        // false past the cap, the count taken only when the answer is
        // true. Counted at every level — a nested flatten's own
        // emission and its re-emission into the parent both — for both
        // are the work the re-splice multiplies, and the final
        // document's lists hold no more elements than the count
        // allows.
        public bool TakeElement()
        {
            if (_elements >= HeadProjects.MaxFlattenedElements)
            {
                return false;
            }

            _elements++;
            return true;
        }
    }
}
