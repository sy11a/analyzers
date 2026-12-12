namespace Sy11a.Lint.Report;

// Thrown by TrustRoots.ResolveAsync when the lint cannot determine where the trusted roots
// live (no NUGET_PACKAGES, `dotnet nuget locals` produced no path, etc). The CLI converts
// it into a SY-MANIFEST-style tool problem and an exit 2. Also thrown by
// RestoreHomeBinds.Prepare for an outside-$HOME packages root whose owner or chain
// another account could control (#1426); BuildSandboxStage turns that into SY-TRUST.
internal sealed class TrustFailureException : Exception
{
    public TrustFailureException(string message) : base(message) { }

    public TrustFailureException(string message, Exception innerException) : base(message, innerException) { }
}
