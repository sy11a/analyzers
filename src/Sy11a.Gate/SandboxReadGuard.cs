namespace Sy11a.Gate;

// One read of the host's file system that a sandbox plan makes before any
// sandbox starts, with the failures the file system can answer it with -
// an I/O error, a refused access, a path the platform cannot take or a
// value no path can be made of - turned into the plan's own refusal
// (BuildSandboxException, SY-SANDBOX) in the caller's words, never a raw
// crash out of the plan. The lint's restore plan (RestoreHomeBinds' warm
// test) and the arch tool's git closure (ToolGitDirectories' pointers,
// #1441) read through it.
public static class SandboxReadGuard
{
    // The answer of `read`, or the refusal `refusal` words for its failure.
    public static T Refusing<T>(Func<T> read, Func<Exception, string> refusal)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(refusal);
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw new BuildSandboxException(refusal(ex), ex);
        }
    }
}
