using Sy11a.Gate;

namespace Sy11a.Deps.Rules;

// The rule table of `sy11a-deps` (case 0011 R-080): the platform rules of
// milestone 1 and the text the report shows for each of them (why / do / not,
// R-055 of case 0003). The package rules SYV0001 to SYV0011 join it with the
// milestones that build them.
internal static class DepsRuleTable
{
    public static IReadOnlyList<RuleInfo> All { get; } =
    [
        // R-060: the host runtime or SDK behind a security patch. Each id
        // is written as a literal here, where the rule-id uniqueness scan
        // of Sy11a.Arch.Tests reads it, and equals the constant of the
        // rule that fires it (HostRules, TfmRules); a test pins the two
        // together.
        new RuleInfo(
            Id: "SYV0020",
            Title: "a host runtime or SDK behind a security patch, past its deadline",
            FullDescription: null,
            HelpUri: null,
            Why: "Every build and every agent run on the host executes the installed runtime and SDK. A later patch of the same channel lists CVEs that this version still carries, and the fixes are public, so the gap is a published map to an exploit.",
            Do: "install the latest patch of the channel (the runtime, and the SDK of the same feature band) through the host's package manager or the weekly patch timer; the deadline is 7 days from the patch's release date, and 0 days when one of its CVEs is in CISA KEV",
            Not: "// dotnet --list-runtimes\nMicrosoft.NETCore.App 10.0.6   // a later patch of the channel lists CVEs"),
        // R-060: the host runtime or SDK past end of support.
        new RuleInfo(
            Id: "SYV0021",
            Title: "a host runtime or SDK past end of support",
            FullDescription: null,
            HelpUri: null,
            Why: "A channel past its end-of-support date gets no more security patches: every advisory published after that date stays open on the host for good, and no patch can close it.",
            Do: "move every project that targets the channel to a supported one (SYV0022), then remove the channel's runtimes and SDKs from the host",
            Not: "// dotnet --list-runtimes, after 2026-11-10\nMicrosoft.NETCore.App 9.0.14   // .NET 9 reached end of support on 2026-11-10"),
        // R-062: the project that targets an end-of-support framework.
        new RuleInfo(
            Id: "SYV0022",
            Title: "a project targeting a framework past end of support",
            FullDescription: null,
            HelpUri: null,
            Why: "A project that targets an end-of-support channel needs that runtime on every host that builds, tests or runs it, so it keeps an unpatched platform installed, and the framework it runs on gets no more fixes.",
            Do: "move the project's TargetFramework (or TargetFrameworks) to a supported channel, then remove the old runtime from the hosts (SYV0021)",
            Not: "<TargetFramework>net8.0</TargetFramework>   <!-- .NET 8 reached end of support on 2026-11-10 -->"),
    ];

    // The rules the report names (R-002), through the one selection every
    // rule table shares (`RuleInfo.FiredIn`).
    public static IReadOnlyList<RuleInfo> For(IReadOnlyCollection<Finding> findings)
        => RuleInfo.FiredIn(All, findings);
}
