using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// The eight SYA1xxx rules of `sy11a-arch check` (case 0004 R-060), the
// profile-mode SYA0005 (case 0006 R-052, R-100), and the profile-mode
// metric rules (case 0006 R-060 to R-063, SYA0101 to SYA0107). T11 lands
// the long-form text (`Why`, `Do`, `Not`) here with the operator's
// approval; `FullDescription` and `HelpUri` stay null until a later round
// needs them.
internal static class RuleInfoTable
{
    public static IReadOnlyList<RuleInfo> Rules { get; } =
    [
        new RuleInfo(
            Id: "SYA0005",
            Title: "a new use of a debt edge in a file that did not use it",
            FullDescription: null,
            HelpUri: null,
            Why: "A debt edge records a dependency the legacy code already has; it is not permission for new code. A file that starts using a debt edge spreads the debt the manifest was written to contain.",
            Do: "reach the target through what the file's layer may use, such as an abstraction the layer owns or a service an allowed layer exposes. If the dependency is intended, ask the operator to turn the edge into an ordinary rule in architecture.yaml.",
            Not: "// Web/B.cs did not use DataAccess at the base; the manifest marks Web -> DataAccess as debt\nvar rows = new Acme.DataAccess.OrderRepository().Load(id);"),
        new RuleInfo(
            Id: "SYA0101",
            Title: "Cyclomatic complexity over the threshold",
            FullDescription: null,
            HelpUri: null,
            Why: "A method with many paths through it is hard to read and needs a test per path; past the limit, defects hide in the paths nobody tests.",
            Do: "split the method into smaller ones that each make one decision, or replace branch chains with a lookup or polymorphism",
            Not: "public decimal Price(Order o) { if (...) { ... } else if (...) { ... } switch (...) { ... } /* 30 branches */ }"),
        new RuleInfo(
            Id: "SYA0102",
            Title: "Maintainability index under the threshold",
            FullDescription: null,
            HelpUri: null,
            Why: "A low maintainability index (long, complex code with many operators and operands) predicts code that is expensive to change safely.",
            Do: "extract cohesive parts into named methods or types until each piece is short and does one thing",
            Not: "public void Process() { /* 300 lines of nested conditions and arithmetic */ }"),
        new RuleInfo(
            Id: "SYA0103",
            Title: "Class coupling over the threshold",
            FullDescription: null,
            HelpUri: null,
            Why: "A type or member that uses very many other types breaks whenever any of them changes, and it is hard to test in isolation.",
            Do: "split the type by responsibility so that each part depends on few types; put a facade or an interface in front of a cluster it only passes through",
            Not: "public sealed class OrderService { /* touches 120 distinct types: repositories, mappers, clients, options, ... */ }"),
        new RuleInfo(
            Id: "SYA0104",
            Title: "Depth of inheritance over the threshold",
            FullDescription: null,
            HelpUri: null,
            Why: "A deep inheritance chain spreads one type's behaviour over many base classes; a change to any base affects everything below it.",
            Do: "flatten the hierarchy: compose the behaviours as fields or interfaces instead of inheriting them",
            Not: "public sealed class SpecialOrder : DiscountedOrder { }  // \u2190 PricedOrder \u2190 TrackedOrder \u2190 AuditedOrder \u2190 EntityBase \u2190 ..."),
        new RuleInfo(
            Id: "SYA0107",
            Title: "a method over the complexity threshold got more complex than at the base ref",
            FullDescription: null,
            HelpUri: null,
            Why: "A method that is already over the threshold is debt the legacy code carries, not room to grow. Every branch added to it makes it harder to test and harder to split later, and its value at the base ref is the line a change must not cross.",
            Do: "put the new logic in a new method that stays within the threshold and call it, or simplify the method until its complexity is no higher than at the base ref. Lowering it is always allowed.",
            Not: "// Billing.Sync.Pull() had a cyclomatic complexity of 31 at the base ref (limit 15)\nif (order.IsRetry) { ... }   // added: now 32"),
        new RuleInfo(
            Id: "SYA1001",
            Title: "a `ProjectReference` from which no type is used",
            FullDescription: null,
            HelpUri: null,
            Why: "A project reference from which no type is used is an open door: the next change can start using the other project without anyone deciding that it should.",
            Do: "remove the <ProjectReference>; add it back in the pull request that first needs a type from that project. If the reference only delivers a dll at run time, mark it ReferenceOutputAssembly=\"false\" and copy the output explicitly.",
            Not: "<ProjectReference Include=\"..\\Acme.Billing.Infrastructure\\Acme.Billing.Infrastructure.csproj\" /> <!-- no type from it is used -->"),
        new RuleInfo(
            Id: "SYA1002",
            Title: "a `ProjectReference` the manifest does not allow",
            FullDescription: null,
            HelpUri: null,
            Why: "A project reference the manifest does not allow lets the code take a forbidden dependency at any time; the project graph should already say what the layers may use.",
            Do: "remove the reference and depend on an abstraction the referencing project owns; extend the rule in architecture.yaml only when the dependency is intended",
            Not: "<!-- Acme.Billing.Domain.csproj; Domain's rule does not allow Infrastructure --> <ProjectReference Include=\"..\\Acme.Billing.Infrastructure\\Acme.Billing.Infrastructure.csproj\" />"),
        new RuleInfo(
            Id: "SYA1003",
            Title: "a namespace cycle through several projects",
            FullDescription: null,
            HelpUri: null,
            Why: "A namespace cycle that runs through several projects ties them together, and the analyzer cannot see it, because each compilation holds only one side of the cycle.",
            Do: "break the cycle as for SYA0003: move the shared type into a namespace both may use, or invert one edge through an interface owned by the lower side; a namespace split across projects often hides the cycle",
            Not: "// namespace Acme.Orders is split across projects Orders and Contracts, so no single compilation sees the cycle:\n// project Orders:    Acme.Orders uses Acme.Shipping.Label (project Shipping)\n// project Shipping:  Acme.Shipping uses Acme.Orders.OrderId (project Contracts)"),
        new RuleInfo(
            Id: "SYA1004",
            Title: "a test project reads a repository path without declaring it",
            FullDescription: null,
            HelpUri: null,
            Why: "A test that reads a repository file as text depends on what that file says, and the affected selection runs a test only when the change reaches it: an undeclared read is a test that no change to the file can reach, and the file can change without any test noticing (#1233).",
            Do: "declare the files it reads in the test project's Sy11aTestRepositoryReads item, so the affected selection runs the project when one of them changes",
            Not: "// tests/Sy11a.Cli.SmallTests/ToolRootFile.cs reads src/<tool>/Cli/CliRoot.cs, and the project declares no read:\nFile.ReadAllText(Path.Combine(RepositoryRoot.Find(), \"src\", project, \"Cli\", \"CliRoot.cs\"));"),
        new RuleInfo(
            Id: "SYA1101",
            Title: "a namespace pattern that matches no namespace",
            FullDescription: null,
            HelpUri: null,
            Why: "A namespace pattern that matches no namespace usually has a typo, or names code that was moved or renamed, so the rules meant for that code check nothing.",
            Do: "correct the pattern to the namespace as declared in the code, or remove the layer or module entry when the code is gone",
            Not: "layers:\n  Domain:\n    namespaces: [\"Acme.Biling.Domain\"]   # typo: no such namespace"),
        new RuleInfo(
            Id: "SYA1102",
            Title: "a dead rule",
            FullDescription: null,
            HelpUri: null,
            Why: "A rule, or a target in a rule, that applies to no edge allows something nobody uses: dead text that can later let an unreviewed dependency in.",
            Do: "remove the rule, or the targets in it that nothing uses; add it back in the pull request whose code needs it",
            Not: "rules:\n  - from: Domain\n    to: [Shared, Infrastructure]   # no Domain namespace uses Infrastructure"),
        new RuleInfo(
            Id: "SYA1103",
            Title: "a `debt` edge that occurs in no project",
            FullDescription: null,
            HelpUri: null,
            Why: "A debt edge that occurs nowhere in the solution still permits the dependency, so it could come back without review.",
            Do: "remove the debt rule (or the target from it) in architecture.yaml, in the same pull request that removed the last use",
            Not: "rules:\n  - from: Application\n    to: [Infrastructure]\n    debt: true   # no project has an Application -> Infrastructure use any more"),
        new RuleInfo(
            Id: "SYA1201",
            Title: "a new copy of existing code (Type 1/2 clone) in changed lines",
            FullDescription: null,
            HelpUri: null,
            Why: "A copy carries every bug of the original, and the next fix lands in only one of them. Review sees the new code on its own and cannot tell that it is a copy. Code that is only declarations (using directives and namespace headers, record and primary-constructor parameters, attributes, auto-properties, and table rows of literals and object creations) is not counted; it is listed in the --full report.",
            Do: "extract the shared code into one method or type that both places call, or delete the copy and call the original",
            Not: "// OrderTotals.Sum: the same 30 lines as InvoiceTotals.Sum, with the variables renamed"),
    ];
}
