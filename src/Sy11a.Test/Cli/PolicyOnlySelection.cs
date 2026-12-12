using System.Globalization;
using System.Text;
using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// The policy-only narrowing of `check --affected` (#1126): a change set
// that touches only the shipped policy narrows today's selection to the
// test projects that read the policy as data.
//
// TODAY'S SELECTION of such a change set is the Lint chain, not every
// test project of the repository: the six policy paths live in
// `src/Sy11a.Analyzers`, `AffectedSelector` maps them to that project and
// walks the ProjectReference graph (`src/Sy11a.Gate/Affected/
// AffectedSelector.cs`), and the chain that depends on it is `Sy11a.Lint`
// -> `Sy11a.Lint.Tests` / `Sy11a.Lint.SmallTests` /
// `Sy11a.Lint.EndToEndTests`. The narrowing takes that chain to the
// projects of it that read the changed artifact - the three chain
// projects, narrowed to the ones that read it.
//
// The narrowing is the fail-safe direction: it applies to the paths the
// table names and to nothing else. A change set that mixes a policy path
// with any other path keeps today's selection, and so does a change set
// that touches a file under the policy directories the table does not name
// (the fallback).
//
// The narrowing NARROWS today's selection; it never replaces it. The
// owners are the projects of TODAY's selection that own a changed policy
// path: a project today's selection did not reach is not added (the gate
// would not have run it either, so the narrowing costs time at most, never
// correctness), and the projects that stay keep today's own reason. The
// run keeps today's own full reason too.
//
// The narrowing may only NARROW: a narrowing that would leave NO project
// to run keeps TODAY's selection (a policy change that skipped every test
// that reads it would be a silent bypass - the run would report nothing
// and exit clean). The fallback is the narrowing's own: it happens where
// the intersection is computed, so every path that narrows is covered.
//
// The build is not the selection's business: a full selection builds the
// whole solution (one build, every project under the new policy - the
// check that really covers such a change), and a projects selection builds
// its projects one by one. The narrowing does NOT narrow the build: the
// build stays today's selection, so every project today's selection would
// have compiled is still compiled under the new policy.
//
// This type is the seam of the narrowing: it owns the table
// (`PolicyPathOwners`) and the selection, and `Apply` is its one
// production entry point - the run's selection step narrows the selection
// through it and names no type of its own for the narrowing (the command
// that selects the test projects sits at the SYA0103 coupling ceiling).
// The report line is the seam's own output: it rides along on the narrowed
// selection.
internal sealed record PolicyOnlySelection(IReadOnlySet<string> Owners)
{
    // The policy-only change set, or null when the change set is not
    // policy-only (the change keeps today's selection).
    public static PolicyOnlySelection? For(IReadOnlyList<string> changedFiles)
    {
        ArgumentNullException.ThrowIfNull(changedFiles);

        IReadOnlySet<string>? owners = PolicyPathOwners.OwnersOf(changedFiles);
        return owners is null ? null : new PolicyOnlySelection(owners);
    }

    // Does this project own a changed policy path as data?
    public bool Owns(string projectName)
    {
        ArgumentNullException.ThrowIfNull(projectName);

        return Owners.Contains(projectName);
    }

    // Today's selection narrowed to the owners: the projects of today's
    // selection that own a changed policy path. The owners are taken FROM
    // today's selection, so the narrowing never adds a project today's
    // selection did not reach (an owner the gate would not have run
    // anyway costs time at most, never correctness). The projects it
    // drops are the ones that own no changed policy path: their test
    // outcome does not change (the ownership rule), and their BUILD stays
    // in the run - the build is today's selection.
    //
    // The narrowing may only narrow: a narrowing that would leave NO
    // project to run keeps TODAY's selection (the same selection, the same
    // run projects, the same build targets, and no policy-only line -
    // nothing was narrowed, so the run's report line is today's line). An
    // empty today's selection stays empty: there is nothing to fall back
    // to, which is why the Nothing-affected exit stands for a change set
    // that leaves today's selection empty - unless a project declares a
    // read of a changed file, and then the declared-read widening that
    // follows adds the declaring projects (#1233).
    public AffectedTestSelection Narrow(AffectedTestSelection today)
    {
        ArgumentNullException.ThrowIfNull(today);

        List<TestProject> narrowed = [.. today.TestProjects.Where(project => Owns(project.Name))];
        IReadOnlyList<RunProject> runProjects =
            [.. today.SelectedRunProjects.Where(run => Owns(run.Name))];

        // The fallback of the rule above: the narrowing would empty today's
        // selection, so today's selection stands. A policy change that
        // skipped every test that reads it would be a silent bypass (the
        // run would report nothing and exit clean).
        if (narrowed.Count is 0 && today.TestProjects.Count > 0)
        {
            return today;
        }

        // The build of TODAY's selection and not of the narrowed one: a
        // full selection builds the whole solution, a projects selection
        // builds its projects one by one, and the narrowing changes
        // neither (the build is the real check for a policy-only change).
        List<string>? buildTargets = null;
        if (today.PerProjectBuildTargets is { } targets)
        {
            buildTargets = [.. targets];
        }

        // The report line rides along with the selection it names: the
        // narrowed selection says how many projects it holds and how many
        // today's selection would have held.
        return new AffectedTestSelection(narrowed, runProjects, today.FullReason, buildTargets)
        {
            PolicyOnlyNote = ReportLine(narrowed.Count, today.TestProjects.Count),
        };
    }

    // The production entry point of the narrowing (#1126): today's selection
    // narrowed to the owners of the changed policy paths, or today's selection
    // unchanged when the change set is not policy-only.
    //
    // The change set decides: a change set whose every path the table names
    // is policy-only (the owners narrow the selection), and every other change
    // set - a mixed change set, or a file under the policy directories the
    // table does not name - keeps today's selection (the fail-safe
    // direction).
    //
    // The narrowing may only narrow: a narrowing that would leave no project
    // to run keeps today's selection (the fallback of `Narrow`), so a
    // policy-only change never skips every test that reads it.
    //
    // The seam is one narrow type: it owns the table (`PolicyPathOwners`)
    // and the selection, and it is the only thing the run's selection step
    // names to narrow the selection. The report line is the seam's own
    // output: it rides along on the narrowed selection.
    public static AffectedTestSelection Apply(
        AffectedTestSelection today,
        IReadOnlyList<string> changedFiles)
    {
        ArgumentNullException.ThrowIfNull(today);
        ArgumentNullException.ThrowIfNull(changedFiles);

        PolicyOnlySelection? policyOnly = For(changedFiles);
        return policyOnly is null
            ? today
            : policyOnly.Narrow(today);
    }

    // The report line of the narrowing: "policy-only change: N projects
    // instead of M". N is the number of projects the narrowing selected,
    // M the number today's selection would have selected. Every other
    // change has no such line: its report line is today's line.
    public static string ReportLine(int narrowed, int today)
    {
        StringBuilder sb = new();
        _ = sb.AppendLine();
        _ = sb.AppendLine(CultureInfo.InvariantCulture, $"policy-only change: {narrowed} projects instead of {today}");
        return sb.ToString();
    }
}
