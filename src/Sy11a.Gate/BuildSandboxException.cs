namespace Sy11a.Gate;

// The single typed failure a `BuildSandbox` can raise at setup time
// (decision 0009, "Failure"). Today the only setup-time failure is a
// read-only path the caller listed that does not exist on the host: silently
// mounting nothing there would run the build with an unprotected trusted root
// (or, in the policy-files case, no policy), so the gate fails closed.
// `BuildSandboxArguments.Build` throws this exception from the constructor;
// `BuildProcess.RunAsync` lets it propagate, so a sandbox that cannot be set
// up is observable to the caller as a typed exception rather than being
// swallowed into a `BuildProcessResult`. The lint maps this to the
// SY-SANDBOX exit-2 condition (PR B).
//
// The message names the path that caused the failure: an operator who reads
// the message alone can see which trusted root the gate refused to mount.
public sealed class BuildSandboxException : Exception
{
    public BuildSandboxException(string message)
        : base(message)
    {
    }

    public BuildSandboxException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
