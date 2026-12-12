using System.Reflection;

namespace Sy11a.Gate;

// Who writes the report of a run (#794): the name of the gate in the SARIF
// run and in the Markdown header (like `sy11a-deps`), the version of the
// gate as the SARIF run names it, the writers the text of the run goes
// to, and - opt-in, null for every gate but the one that binds it - the
// mask of the paths the report itself carries (M4 of the review over
// #1300 + #1305): a gate whose repository root is named text like any
// other (the opsec gate: a checkout named after the client) binds one,
// and the `sarif: <path>` line, the SY-WORKSPACE refusal and the SARIF's
// originalUriBaseIds go through it before they are written. `For` reads
// the version off the gate's own assembly.
public sealed record SarifReportTool(string Name, string Version, TextWriter Stdout, TextWriter Stderr, Func<string, string>? ShownMask = null)
{
    // The informational version as built — the "+metadata" suffix stays —
    // else the assembly version, else "0.0.0".
    public static SarifReportTool For(string name, Assembly assembly, TextWriter stdout, TextWriter stderr, Func<string, string>? shownMask = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString()
            ?? "0.0.0";
        return new SarifReportTool(name, version, stdout, stderr, shownMask);
    }

    // The shown form of a text the report carries: through the gate's own
    // mask when it bound one, the text itself when it did not - a gate that
    // binds no mask sees its bytes unchanged.
    public string Shown(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return ShownMask is { } mask ? mask(text) : text;
    }
}
