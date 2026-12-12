namespace Sy11a.Lint.Cli.Profile;

// A profile-mode condition that is exit 2 with a message (R-005) but neither
// an AffectedException (git, reported as SY-GIT) nor a TrustFailureException
// (SY-TRUST): a gate.json the gate cannot use, a workspace whose temporary
// directory would land inside the repository (R-004), a missing targets
// file. ProfileCheck maps it to a SY-WORKSPACE problem in an error-status
// report when the workspace is safe to write into, and to the stdout/stderr-
// only path otherwise (R-001 / R-004: profile mode writes nothing into the
// repository).
internal sealed class ProfileException : Exception
{
    public ProfileException(string message)
        : base(message)
    {
    }

    public ProfileException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
