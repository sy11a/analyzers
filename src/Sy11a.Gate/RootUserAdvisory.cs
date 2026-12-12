using System.Runtime.InteropServices;
using Sy11a.Gate.FileTree;

namespace Sy11a.Gate;

// The uid-0 advisory (#995 item 3): the ACCEPTED limit of a gate that runs
// as root. The ownership check of the sandbox program (#961) holds the
// program and every directory of both its chains root-owned and free of the
// group-write and the world-write bit - a check that assumes the gate does
// NOT run as root. A root run has no such protection: root may replace the
// program the sandbox starts (/usr/bin/bwrap) with its own, and the code
// under check - the restore runs it, with the repository's own rights -
// runs with the same rights, so the ownership check of a root run proves
// nothing. A rootless container that maps the user to uid 0 is the same
// shape.
//
// The limit is ACCEPTED (decision 0009): the advisory is a NOTICE, never a
// refusal. It changes no exit code and no verdict of the report - the run
// continues and says so. A new rule id would be a new gate condition, and
// the operator's rule is that this limit is accepted and not gated: the
// gate refuses what it can check and says what it cannot.
//
// The NOTICE lives HERE, in the gate, because the gate is the layer the two
// tools that run the sandbox program share (sy11a-lint's check and
// sy11a-test's check both resolve the sandbox program through
// SandboxProgramTrust): ONE copy of the detection (the geteuid read), of
// the words and of the line's shape. Each tool asks for the one line below
// and writes it to its OWN surface (its stderr) under its own name;
// there is no second geteuid read and no second copy of the words, which
// the clone rule (SYA1201) would name as two.
//
// The geteuid read itself is public for the same reason: the tools that
// check the ownership of the trees they made ask the gate for the uid it
// reads (the test tool's base-tree cleanup), and a read of their own
// would be a second copy of it.
public static partial class RootUserAdvisory
{
    // The advisory's own words: what this run cannot protect, and why.
    private const string AdvisoryText =
        "the gate runs as root (effective uid 0), so the ownership check of the sandbox program cannot protect this run: "
        + "a process with root's rights may replace the program the sandbox starts, and the code under check runs with the same rights "
        + "(decision 0009's accepted limit)";

    // The advisory of a given effective uid: the pure shape of the notice,
    // so a test can drive the uid-0 branch on a host that does not run as
    // root. Null for every other uid - the advisory is about root and about
    // nothing else.
    internal static string? MessageFor(uint effectiveUserId)
        => effectiveUserId is 0 ? AdvisoryText : null;

    // The advisory of THIS run: the effective uid of the process - the
    // account the gate runs as, not the real one - read through the gate's
    // own identity read. Null when the gate does not run as root, and null
    // where the sandbox does not exist at all: the sandbox is Linux only,
    // so there is no sandbox program here to protect.
    public static string? CurrentMessage()
    {
        if (!BuildSandboxProbe.IsSupportedPlatform)
        {
            return null;
        }

        try
        {
            return MessageFor(EffectiveUserId());
        }
        catch (Exception ex) when (UnixStat.IsRefusableInteropFailure(ex))
        {
            // The read of the uid failed: the advisory is a notice, and a
            // notice that cannot be read is no notice - never a failure of
            // the run, and never a refusal.
            return null;
        }
    }

    // The line a tool prints: the tool's own name in front of the gate's
    // notice, on the tool's own surface. ONE shape of that line, here: the
    // two tools that run the sandbox program share it, and a copy of it in
    // each of them would be the clone the clone rule (SYA1201) names. The
    // tool supplies the name and writes the line on its own surface; the
    // gate supplies the words and the decision to say them.
    //
    // The line is a VALUE here and the write is the tool's own: the gate
    // hands the tool the line to put on its own surface, and the tool puts
    // it there. A gate that wrote the line itself would take the tool's
    // writer and would do nothing else but the write - the shape the async
    // rules refuse (MA0214 and VSTHRD202 name it from both sides), and the
    // line's shape would still live in ONE place here.
    public static string? CurrentLine(string toolName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);

        // The guard, not a wrapping 'if': the advisory is read once and
        // there is a line only when there is an advisory. The notice stays
        // a notice - the line on the tool's surface, no exit code and no
        // verdict of the report.
        if (CurrentMessage() is not { } advisory)
        {
            return null;
        }

        return $"{toolName}: advisory: {advisory}";
    }

    // The effective uid of the process: the account the gate runs as. The
    // read is the gate's own (the stat read is UnixStat's, the identity of
    // the process is this one), and it follows the house shape of the
    // other libc reads: source-generated marshalling (SYSLIB1054's
    // LibraryImport), the search-path flags CA5392 demands and CA5393
    // allows (System32: libc is a library of the operating system), and no
    // errno read (SetLastError is false: the answer is the return value).
    //
    // Public because the tools that share the gate's one geteuid read ask
    // it for it: the test tool's base-tree cleanup checks every entry of
    // the tree it made against the account the run runs as, and a second
    // geteuid read in the tool would be the copy the clone rule (SYA1201)
    // would name.
    public static uint EffectiveUserId() => UnsafeNativeMethods.GetEuid();

    // CA1060 keeps every P/Invoke inside a holder named *NativeMethods.
    private static partial class UnsafeNativeMethods
    {
        [LibraryImport("libc", EntryPoint = "geteuid", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial uint GetEuid();
    }
}
