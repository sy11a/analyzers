namespace Sy11a.Gate;

// MSBuild splits `-p:Name=Value` on ';' and ',' and treats '%' specially,
// so a value like "x;NoWarn=CA1822" or "x,y" or "100%" would become two
// properties. Escape ';' and ',' to %3B and %2C so they stay literal, and
// escape '%' to %25 first so the '%' the next two passes write is not
// itself re-escaped (the round trip is "%" -> "%25" only). Shared between
// sy11a-lint's BuildRunner (through WorkspaceDefaults) and the tool restore
// (ToolRestoreRun.Arguments), so the build, the restore and the
// MSBuildWorkspace see the same value. #1369 S4-1a: it lives in Sy11a.Gate
// itself so ToolRestoreRun reaches it without a Sy11a.Gate.Workspace edge.
public static class BuildPropertyValue
{
    public static string Escape(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value
            .Replace("%", "%25", StringComparison.Ordinal)
            .Replace(";", "%3B", StringComparison.Ordinal)
            .Replace(",", "%2C", StringComparison.Ordinal);
    }
}
