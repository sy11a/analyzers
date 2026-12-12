using System.Runtime.CompilerServices;
using Sy11a.Gate.BuildLogger;

namespace Sy11a.Gate.MsbuildEvidence;

// The binlog replay (case 0006 step 2 T5, ruling 2026-10-18). With
// `build.tool: msbuild`, msbuild.exe writes the binlog the BuildRunner
// pointed it at (`-bl:<runDir>/msbuild-<guid>.binlog`); the dotnet build
// logger cannot be loaded by .NET Framework msbuild, so the build-evidence
// record is reconstructed here instead. The replay feeds the binlog's events
// into the same Sy11a.Gate.BuildLogger.Sy11aBuildLogger the dotnet build
// would have loaded - the produced `build-evidence.json` equals the one a
// dotnet build writes once paths are normalised (the spec's golden test), so
// BuildEvidenceReader and the rest of the pipeline see no difference between
// dotnet and msbuild modes.
//
// Replayer is the only public type; the upstream Sy11a.Lint adapter calls
// Replayer.ReplayAsync with the binlog path, the evidence record path, the
// trusted dotnet path and (from case 0006 step 2 T5 hardening) the pinned
// SDK version, and folds a failure into a SY-BUILDLOG finding the same way
// the lint's pre-replay detection used to. The JIT binds the assemblies a
// method's IL names when it compiles that method (an inlined callee counts
// as part of the caller), so the order is kept by structure: ReplayAsync and
// the helpers it calls before the replay name no Microsoft.Build type,
// EnsureRegistered runs the locator first, and only then does the replay
// lambda run ReplayCore, the one method that names Microsoft.Build types.
// ReplayCore is [NoInlining] so no JIT inlining decision can move its IL into
// a method that is compiled earlier; EnsureRegistered is [NoInlining] to keep
// the locator calls in a unit of their own.

public static class Replayer
{
    // The ToolProblem id the pipeline's AnyEvidenceProblem detection already
    // matches on. Sharing the id means a replay failure blocks retry and is
    // folded into the report the same way the BuildEvidenceReader's
    // SY-BUILDLOG was, with no second code path.
    public const string ProblemId = BuildEvidenceReader.ProblemId;

    // The single public entry point. The pipeline calls this after
    // BuildRunner returned with a non-null binlog path (the binlog was written
    // and the binlog file still exists on disk). The replay reads the binlog
    // off-thread (the SDK reader is synchronous and blocking) and calls
    // Sy11aBuildLogger.Shutdown, which writes the evidence record atomically
    // at the supplied path. A null/synchronous cancellation propagates as
    // OperationCanceledException; the pipeline handles cancellation the same
    // way it does for a build.
    //
    // `sdkVersion` is the SDK version the lint pinned (TrustRoots.SdkVersion,
    // from `dotnet --version` in the build's working directory); the
    // under-root filter (not the pin match) refuses a foreign SDK whose
    // MSBuild folder name would otherwise match the pin but lies outside
    // the trusted install root. The argument is optional so callers that
    // have no trust context (the existing tests, for one) keep compiling.
    public static async Task<ReplayerOutcome> ReplayAsync(
        string binlogPath,
        string evidenceRecordPath,
        string trustedDotnetPath,
        CancellationToken cancellationToken,
        string? sdkVersion = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(binlogPath);
        ArgumentException.ThrowIfNullOrEmpty(evidenceRecordPath);
        ArgumentException.ThrowIfNullOrEmpty(trustedDotnetPath);

        try
        {
            EnsureRegistered(trustedDotnetPath, sdkVersion);

            return await Task.Run(
                () => ReplayCore(binlogPath, evidenceRecordPath, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ReplayerOutcome.Failure(MapToProblem(ex, binlogPath));
        }
    }

    // Maps every replay failure to a SY-BUILDLOG finding. Type references
    // here are all in System or System.IO (or in this assembly) so the JIT
    // compiling this method does not need to load Microsoft.Build.
    private static ToolProblem MapToProblem(Exception ex, string binlogPath)
    {
        return ex switch
        {
            // Per ruling 2026-10-18: the SDK's binlog reader raises
            // NotSupportedException when the binlog's file format is newer
            // than the SDK can read. ReplayCore catches it locally so
            // PlatformNotSupportedException or MSBuild subscribe errors
            // outside source.Replay fall through to the general path; the
            // message names the cause and points at the operator's two
            // upgrade knobs (the .NET SDK the global.json pins, and
            // sy11a-lint itself).
            BinlogFormatTooNewException tooNew => new ToolProblem(
                ProblemId,
                $"SY-BUILDLOG: binlog format is newer than this reader ({tooNew.Message}); update the .NET SDK and sy11a-lint (binlog at {binlogPath})"),
            BinlogReplaySetupException setup => ProblemFor(setup.Message),
            // The IOException-derived arms (FileLoadException,
            // FileNotFoundException, EndOfStreamException, the general
            // IOException) share the same author order - more specific
            // types first, general IOException last - and the
            // FileNotFoundException `when` guard must precede any path
            // that names the binlog itself as the missing file. They
            // live in MapIOExceptionProblem below so MapToProblem stays
            // under the MA0051 length cap. InvalidDataException is a
            // SystemException but NOT an IOException (it lives in
            // System.IO but derives from SystemException directly), so
            // it stays here in the outer switch where the error chain
            // is unambiguous.
            System.IO.IOException io => MapIOExceptionProblem(io, binlogPath),
            System.IO.InvalidDataException or FormatException => ProblemFor(
                $"binlog at {binlogPath} is corrupt: {ex.Message}"),
            ArgumentException arg => ProblemFor(
                $"could not read binlog at {binlogPath}: {arg.Message}"),
            // Raised by a corrupt binlog, or by
            // MSBuildLocator.RegisterInstance when Microsoft.Build has
            // already loaded into this process.
            InvalidOperationException invalid => ProblemFor(
                $"binlog replay failed: {invalid.Message}"),
            UnauthorizedAccessException unauth => ProblemFor(
                $"could not open binlog at {binlogPath}: {unauth.Message}"),
            // LoggerException is raised by Microsoft.Build on Shutdown
            // (e.g. when a sink the build wired up throws). Referencing
            // the type would pull Microsoft.Build.Framework into the JIT
            // before MSBuildLocator ran, so the dispatch matches by type
            // name only.
            var logger when string.Equals(
                logger.GetType().FullName,
                "Microsoft.Build.Framework.LoggerException",
                StringComparison.Ordinal) => ProblemFor(
                    $"MSBuild logger error during binlog replay: {logger.Message}"),
            _ => ProblemFor($"binlog replay failed: {ex.Message}"),
        };
    }

    // The IOException-derived dispatch from MapToProblem. Order matters:
    // FileLoadException and FileNotFoundException must precede the general
    // IOException arm (they are subclasses), and the FileNotFoundException
    // `when` guard must precede any path that names the binlog itself as
    // the missing file. EndOfStreamException is also an IOException
    // subclass; its specific message precedes the general IOException
    // fallback.
    //
    // FileLoadException: the cause is the SDK's MSBuild assemblies (the
    // gate refused to load them ahead of MSBuildLocator), not the binlog;
    // the binlog may never be touched.
    //
    // FileNotFoundException: MSBuildLocator selected the under-root
    // instance, but the SDK's own MSBuild assemblies still need to
    // resolve at JIT time: a missing assembly there is an SDK load
    // failure, not a missing binlog. FileName names the file the binder
    // could not find; when it equals the binlog path the missing file is
    // the binlog itself and the general IOException branch below names
    // the cause. Comparison uses PathHelper.PathsEqual so the binlog
    // path the MSBuild binder saw and the binlog path BuildRunner
    // passed in compare equal under the OS-default casing rule.
    private static ToolProblem MapIOExceptionProblem(System.IO.IOException io, string binlogPath)
    {
        if (io is System.IO.FileLoadException load)
        {
            return ProblemFor($"could not load MSBuild from the SDK: {load.Message}");
        }

        if (io is System.IO.FileNotFoundException missingFile
            && !string.IsNullOrEmpty(missingFile.FileName)
            && !PathHelper.PathsEqual(missingFile.FileName, binlogPath))
        {
            return ProblemFor($"could not load MSBuild from the SDK: {missingFile.Message}");
        }

        if (io is System.IO.EndOfStreamException end)
        {
            return ProblemFor($"binlog at {binlogPath} ended unexpectedly: {end.Message}");
        }

        return ProblemFor($"could not read binlog at {binlogPath}: {io.Message}");
    }

    // The wrap of a runtime message into a SY-BUILDLOG finding. Centralised
    // so the message prefix stays identical (the binary tests pin the id).
    private static ToolProblem ProblemFor(string detail)
        => new(ProblemId, $"SY-BUILDLOG: {detail}");

    // [NoInlining]: the JIT binds Microsoft.Build when it compiles a method that
    // names its types, and that must happen only after EnsureRegistered above
    // has run. This method is the only one that names them
    // (Microsoft.Build.Logging.BinaryLogReplayEventSource, and
    // Sy11aBuildLogger, which implements the Microsoft.Build.Framework logger
    // interfaces); its only caller is the lambda handed to Task.Run, compiled
    // when it first runs, after the locator. The attribute stops the JIT from
    // folding this IL into that lambda or into ReplayAsync's state machine,
    // either of which could be compiled before the locator in another
    // arrangement. The local catch on NotSupportedException is the single place
    // that turns a format-too-new binlog into the SY-BUILDLOG message; the `when`
    // guard excludes PlatformNotSupportedException (it's not a binlog
    // version error). MSBuild's "missing subscriber" and "subscribe
    // called twice" errors cannot fire here: Sy11aBuildLogger subscribes
    // to the event source exactly once in Initialize, so neither
    // BinaryLogger.MissingSubscribeCallback nor the SDK's multi-subscribe
    // error is reachable from the local catch. Any other exception
    // (a PlatformNotSupportedException, a subscribe error, an SDK
    // assembly missing) takes the general path in ReplayAsync.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ReplayerOutcome ReplayCore(
        string binlogPath,
        string evidenceRecordPath,
        CancellationToken cancellationToken)
    {
        Microsoft.Build.Logging.BinaryLogReplayEventSource source = new();
        Sy11aBuildLogger logger = new() { Parameters = evidenceRecordPath };
        logger.Initialize(source);
        try
        {
            source.Replay(binlogPath, cancellationToken);
        }
        catch (NotSupportedException ex) when (ex is not PlatformNotSupportedException)
        {
            throw new BinlogFormatTooNewException(ex.Message, ex);
        }
        // BinaryLogReplayEventSource.Replay returns silently on cancellation, so a partial
        // build-evidence.json would otherwise be written next; reject before Shutdown.
        cancellationToken.ThrowIfCancellationRequested();
        logger.Shutdown();

        return ReplayerOutcome.Success(evidenceRecordPath);
    }

    // [NoInlining]: see ReplayCore. The locator registration is the step that
    // has to run before ReplayCore is compiled; it names only
    // Microsoft.Build.Locator types, which do not need Microsoft.Build, and
    // the attribute keeps that call in a unit of its own.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void EnsureRegistered(string trustedDotnetPath, string? sdkVersion)
        => LocatorSetup.EnsureRegistered(trustedDotnetPath, sdkVersion);
}
