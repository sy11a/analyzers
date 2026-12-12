using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;
using Sy11a.Gate;
using Sy11a.Metrics;

namespace Sy11a.Arch.Cli;

// The repository boundary of the metric measurements of sy11a-arch
// (#686). One place for the calls every measurement site makes: For and Of
// create the scope of a repository, IsOutside gives the delegate that tells
// whether a type comes from outside the repository, and Measure computes
// the metrics of a compilation within that boundary.
//
// The root is canonical: Of resolves the links of the path through
// PathHelper.ResolveFinal (RootFromDirectory then normalizes it), and a
// root whose links cannot be resolved throws UnresolvableRootException,
// which reaches Program.ReportUnexpected (exit 2). A reference is inside when its spelled path is under that root, when
// its canonical path is under it, or when a spelled ancestor of it
// resolves to it, so an in-repository link that points outside stays
// inside, as for the analyzer, and a workspace reached through a symlink
// still matches; a reference whose links cannot be resolved is outside
// unless its spelled path is under the root. The looseness is accepted: a
// spelled parent outside the repository that links to the root counts as
// inside for sy11a-arch and as outside for the analyzer, which compares
// spelled paths only; the canonical check has the same looseness.
//
// The scope is null when the caller does not know the repository: the
// boundary is then unknown, no type is outside it, and every base is
// walked.
//
// One instance belongs to one run: the command that resolves the
// repository root creates the scope, and the scope keeps the paths it
// resolved for that run only, so another run never sees those answers.
// The class is therefore never static.
internal sealed class RepositoryBoundaryScope
{
    // The paths this instance resolved: the answers are the run's own, so
    // a path is resolved once for the run and no other run ever sees the
    // answer.
    private readonly ConcurrentDictionary<string, string?> _resolved;

    // The delegate of each compilation this instance was asked about: a
    // compilation gets one delegate, so the answers it caches (one per
    // reference path) serve every symbol that is measured against it.
    private readonly ConcurrentDictionary<Compilation, Func<INamedTypeSymbol, bool>> _delegates = new(ReferenceEqualityComparer.Instance);

    private RepositoryBoundaryScope(string boundaryRoot, ConcurrentDictionary<string, string?> resolved)
    {
        BoundaryRoot = boundaryRoot;
        _resolved = resolved;
    }

    // The boundary root of the repository: the canonical directory with a
    // trailing '/', so that only a path under that directory matches.
    public string BoundaryRoot { get; }

    // The scope of a repository: the cache is built first and the root is
    // resolved through it - an unresolvable root throws
    // UnresolvableRootException (exit 2) - and the boundary root is
    // computed from the resolved root, so the scope answers from the very
    // cache it holds and the run resolves the repository root once.
    public static RepositoryBoundaryScope Of(string repositoryRoot)
    {
        ConcurrentDictionary<string, string?> cache = new(RepositoryBoundary.PathComparer);
        string resolvedRoot = cache.GetOrAdd(repositoryRoot, p => PathHelper.ResolveFinal(p))
            ?? throw UnresolvableRootException.For(repositoryRoot);
        string boundaryRoot = RepositoryBoundary.RootFromDirectory(resolvedRoot);

        return new RepositoryBoundaryScope(boundaryRoot, cache);
    }

    // The scope of a repository, or null when the caller does not know it:
    // the boundary is then unknown and every base is walked.
    public static RepositoryBoundaryScope? For(string? repositoryRoot)
        => string.IsNullOrEmpty(repositoryRoot) ? null : Of(repositoryRoot);

    // The delegate that tells whether a type comes from outside the
    // repository: one per compilation, so the answer for a reference path
    // is computed once however many symbols are measured.
    public Func<INamedTypeSymbol, bool> IsOutside(Compilation compilation)
    {
        return _delegates.GetOrAdd(
            compilation,
            static (c, scope) => RepositoryBoundary.IsOutside(c, scope.BoundaryRoot, path => scope.Resolve(path)),
            this);
    }

    // The metrics of a compilation within the boundary of the run; a null
    // scope (unknown root) gives no delegate, so every base is walked.
    public static CodeMetricData Measure(
        RepositoryBoundaryScope? boundary,
        Compilation compilation,
        CancellationToken cancellationToken)
    {
        return CodeMetricData.Compute(new MetricsContext(
            compilation,
            cancellationToken,
            isOutsideRepository: boundary?.IsOutside(compilation)));
    }

    // The canonical form of a path, as this run resolved it, or null when
    // the path cannot be resolved: the answer is kept, so a path is
    // resolved once for the run.
    private string? Resolve(string path) => _resolved.GetOrAdd(path, p => PathHelper.ResolveFinal(p));
}
