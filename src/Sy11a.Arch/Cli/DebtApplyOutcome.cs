using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Arch.Cli;

// The outcome of the splice-and-validate step (case 0004 R-066 step 5).
// `Failed` means a tool failure (cannot read the file, the merged text
// does not parse, the re-evaluation surfaces findings the run did not
// itself report); `NotChanged` means the merged text is byte-identical
// to the original, so no write happens; `Written` carries the
// re-parsed manifest of the text that was written.
internal abstract record DebtApplyOutcome
{
    internal sealed record Written(ArchitectureManifest Manifest) : DebtApplyOutcome;

    internal sealed record NotChanged : DebtApplyOutcome;

    internal sealed record Failed : DebtApplyOutcome;
}
