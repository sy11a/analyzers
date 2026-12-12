namespace Sy11a.Lint.SmallTests;

/// <summary>
/// Consumer-controlled text a message must write out once: a backtick, a line break and a right-to-left override, and the
/// spelling the neutraliser gives them (each as \uXXXX, the backslash not doubled).
/// </summary>
internal static class HostileSpelling
{
    public const string Marks = "`\n\u202E";

    public const string MarksShown = "\\u0060\\u000A\\u202E";

    public const string Framework = "net10.0" + Marks;

    public const string FrameworkShown = "net10.0" + MarksShown;
}
