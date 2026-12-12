using System.Diagnostics.CodeAnalysis;
using Sy11a.Gate;

namespace Sy11a.Test;

// The tool's own finding rules, in the shape of the lint's BypassRules.
internal static class TestRules
{
    private static readonly IReadOnlyDictionary<string, RuleInfo> _table =
        new Dictionary<string, RuleInfo>(StringComparer.Ordinal)
        {
            ["SYT-FAIL"] = new RuleInfo(
                "SYT-FAIL",
                "A test failed",
                FullDescription: null,
                HelpUri: null,
                Why: "a test run must pass for the change to merge; a failing test is a regression or an outdated expectation.",
                Do: "fix the code the test covers, or update the test if the behaviour legitimately changed; never weaken an assert.",
                Not: "changing the expected value so the assert stops firing"),
            ["SYT-NOTESTS"] = new RuleInfo(
                "SYT-NOTESTS",
                "A test project ran zero tests",
                FullDescription: null,
                HelpUri: null,
                Why: "a project that silently runs no tests looks green while nothing is verified; the runner reports exit code 8 for it.",
                Do: "restore the missing [Fact]/[Theory] methods, or remove the project if it is no longer a test project.",
                Not: "renaming test methods so discovery misses them"),
            ["SYT-TIMEOUT"] = new RuleInfo(
                "SYT-TIMEOUT",
                "A test project exceeded its tier timeout",
                FullDescription: null,
                HelpUri: null,
                Why: "each tier has a time limit (small 1 min, medium 5 min, large 15 min); a project that needs longer slows every gate run and hides unbounded waits.",
                Do: "speed up the tests, split the project, or move the slow tests to a higher tier that fits.",
                Not: "raising the project's tier only so the timeout stops firing"),
            ["SYT-DELETED"] = new RuleInfo(
                "SYT-DELETED",
                "A test was removed",
                FullDescription: null,
                HelpUri: null,
                Why: "a deleted or disabled test hides a regression as well as a fixed bug; the reviewer must see each removal.",
                Do: "keep the test, or say in the PR why it is obsolete.",
                Not: "deleting a failing test to make the gate pass"),
            ["SYT-FLAKY"] = new RuleInfo(
                "SYT-FLAKY",
                "A test passed only on the retry",
                FullDescription: null,
                HelpUri: null,
                Why: "a test that fails and then passes without a code change is nondeterministic; it erodes trust in every red run.",
                Do: "find the nondeterminism (time, order, shared state, races) and remove it.",
                Not: "adding a retry, a longer timeout or a sleep to the test"),
            ["SYT-COVERAGE"] = new RuleInfo(
                "SYT-COVERAGE",
                "Changed lines are not covered by tests",
                FullDescription: null,
                HelpUri: null,
                Why: "a changed line no test executes is a change nobody verified; coverage of the changed lines is the cheapest signal that the change came with tests.",
                Do: "add or extend a test (of any tier) that executes the uncovered lines and asserts their effect.",
                Not: "a test that only executes the lines without asserting anything, or excluding the file from coverage"),
            ["SYT-CRAP"] = new RuleInfo(
                "SYT-CRAP",
                "A changed method is complex and poorly covered (CRAP)",
                FullDescription: null,
                HelpUri: null,
                Why: "CRAP grows with the square of a method's cyclomatic complexity and the cube of its uncovered share; a complex method that tests barely run is where regressions hide.",
                Do: "cover the method's paths with tests that assert their effects, or split it into smaller methods.",
                Not: "tests that only execute the lines without asserting, or excluding the method from coverage"),
            ["SYT-COMPLEX"] = new RuleInfo(
                "SYT-COMPLEX",
                "A complex changed method lacks small tests",
                FullDescription: null,
                HelpUri: null,
                Why: "a method with cyclomatic complexity of 10 or more has too many paths to verify through medium or large tests alone; small tests pin each branch cheaply.",
                Do: "add small-tier tests that drive the method's branches, or split the method until each part is simple.",
                Not: "moving the method to a project no small test project references, or tests that reach the branches without asserting"),
            ["SYT-UNTESTED"] = new RuleInfo(
                "SYT-UNTESTED",
                "A production project has no test project referencing it",
                FullDescription: null,
                HelpUri: null,
                Why: "a production project that no test project references has no test that can catch a regression in it (0001 R-061).",
                Do: "add tests for it in a test project that references the project directly, or move its code into a project that has them.",
                Not: "a reference from a test project with no tests behind it, or loading the project only as an analyzer"),
            ["SYT-VACUOUS"] = new RuleInfo(
                "SYT-VACUOUS",
                "A new or changed test row passes on the base commit as well",
                FullDescription: null,
                HelpUri: null,
                Why: "a row that passes without the change proves nothing about the change; it can only guard behaviour the base already had (R-103).",
                Do: "make the row fail on the base commit by driving the input the change handles and asserting what the change adds; mark a deliberate guard of existing behaviour with [Trait(\"Pins\", reason)].",
                Not: "deleting the row, or adding a Pins trait to a row that is meant to show the change"),
            ["SYT-PINNED"] = new RuleInfo(
                "SYT-PINNED",
                "A test row is marked as pinning existing behaviour",
                FullDescription: null,
                HelpUri: null,
                Why: "a Pins marker exempts a row from the vacuity check, so the reviewer must see every pin and judge that it guards the change (R-103).",
                Do: "confirm in the review that the pin guards the change; remove the marker from a row that fails on the base commit.",
                Not: "marking a row as a pin only to silence SYT-VACUOUS"),
            ["SYT-VACUITY-UNRUN"] = new RuleInfo(
                "SYT-VACUITY-UNRUN",
                "A test row was not run on the base commit",
                FullDescription: null,
                HelpUri: null,
                Why: "when the base run is no evidence (the head's tests do not build against the base, the row is missing from the report, the class crashed, the tier is large or the time guard fired) vacuity was not measured (R-103).",
                Do: "check these rows by hand or by the mutation run.",
                Not: "reading the missing evidence as a pass"),
        };

    public static bool TryGet(string id, [NotNullWhen(true)] out RuleInfo? rule) => _table.TryGetValue(id, out rule);

    public static IReadOnlyList<RuleInfo> For(IEnumerable<string> ids)
    {
        List<RuleInfo> rules = [];
        foreach (string id in ids.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (_table.TryGetValue(id, out RuleInfo? rule))
            {
                rules.Add(rule);
            }
        }

        return rules;
    }
}
