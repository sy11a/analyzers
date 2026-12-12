namespace Sy11a.Gate;

// The single typed refusal of the tool cache root (#1094, the #972 review's
// minor 1). The cache root is the parent of every external tool the gate's
// installers start - the pinned jscpd binary of the arch tool, the pinned
// dotnet-stryker tool of the test tool - so it must be an absolute path under
// a rooted home: a relative one (HOME=relative) would make those tools
// bare-ish names the kernel's PATH search could resolve to a program of the
// code under check.
//
// The computation of the cache root fails closed with this exception, and
// every caller maps it to its OWN failure answer (the arch tool's SY-JSCPD
// tool problem, the test tool's install failure) - never an unhandled
// crash. The message names the home that could not be used and the way out,
// so an operator who reads it alone can fix the run.
public sealed class ToolCacheRootException : Exception
{
    public ToolCacheRootException(string message)
        : base(message)
    {
    }

    public ToolCacheRootException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
