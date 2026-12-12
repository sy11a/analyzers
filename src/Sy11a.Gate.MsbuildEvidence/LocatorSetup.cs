using System.Runtime.CompilerServices;
using Microsoft.Build.Locator;

namespace Sy11a.Gate.MsbuildEvidence;

// The MSBuild locator step for the binlog replay (case 0006 step 2 T5, ruling
// 2026-10-18). MSBuildLocator must run BEFORE any Microsoft.Build type is
// touched, or the runtime loads MSBuild from whichever SDK its probing finds
// (a different SDK than the trusted one, which would let a tampered SDK produce
// records the gate reads). The trusted dotnet path is what the pipeline already
// uses (CheckCommand resolves it via TrustRoots.ResolveTrustedDotnetPath), and
// the locator registration accepts only an instance whose MSBuild path lies
// under that dotnet's install root. Anything else is a SY-BUILDLOG.
//
// When the lint pinned an SDK version (TrustRoots.SdkVersion, taken from
// `dotnet --version` in the build's working directory and threaded by
// Sy11a.Lint.Check.MsbuildEvidence), the locator must also select the
// instance whose MSBuild folder name equals that pin. A foreign SDK
// whose folder name would match the pin is refused by the under-root
// filter (the security boundary); if no instance under the root matches
// the pin, the run is refused by name so the operator sees what
// `dotnet --version` reported and what the install actually has.
//
// This class names only Microsoft.Build.Locator types, and the locator assembly
// does not depend on Microsoft.Build, so compiling it never loads MSBuild. What
// must not happen before RegisterInstance is the JIT compiling a method that
// names a Microsoft.Build type (the replay core, see Replayer.ReplayCore): the
// runtime would then bind Microsoft.Build from wherever its probing finds it.
// Replayer calls EnsureRegistered first, from a method whose IL names no
// Microsoft.Build type.

internal static class LocatorSetup
{
    // Throws BinlogReplaySetupException when the trusted dotnet carries no SDK
    // locator can find, when the only SDK found lies outside the trusted root,
    // or when a pinned SDK version was requested and no instance under the
    // root matches it. The exception message names the cause so the run reports
    // a specific SY-BUILDLOG; success returns silently (the locator may
    // already be registered; subsequent ReplayAsync calls are idempotent).
    //
    // MSBuildLocator does not expose the registered instance, so we record
    // the MSBuildPath of the instance THIS class registered in the
    // `_registeredMSBuildPath` field. When IsRegistered is true on a
    // subsequent EnsureRegistered call, the field is the only reliable way
    // to confirm the locator still points at an SDK under the trusted root:
    // QueryVisualStudioInstances lists every SDK the layout probes can find
    // (including foreign ones), so a hit there does not prove the registered
    // instance is the one we want. A null field means a caller set up
    // MSBuildLocator ahead of us and we cannot prove its choice is under the
    // install root.
    private static readonly Lock _registrationLock = new();
    private static string? _registeredMSBuildPath;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void EnsureRegistered(string trustedDotnetPath, string? sdkVersion)
    {
        string installRoot = ResolveInstallRoot(trustedDotnetPath);

        lock (_registrationLock)
        {
            if (MSBuildLocator.IsRegistered)
            {
                AssertPreviousRegistrationUnderRoot(installRoot);
                return;
            }

            VisualStudioInstance[] candidates = QueryTrustedCandidates(installRoot);
            VisualStudioInstance selected = SelectInstance(candidates, installRoot, sdkVersion);
            MSBuildLocator.RegisterInstance(selected);
            _registeredMSBuildPath = selected.MSBuildPath;
        }
    }

    // Validates the trusted dotnet path and resolves the install root. Throws
    // BinlogReplaySetupException naming the cause when the path is not usable
    // as a locator root.
    private static string ResolveInstallRoot(string trustedDotnetPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(trustedDotnetPath);
        if (PathHelper.TryFindUntrustedSpelling(trustedDotnetPath, out UntrustedSpelling reason))
        {
            throw new BinlogReplaySetupException(
                $"the trusted dotnet path '{trustedDotnetPath}' {PathHelper.DescribeUntrustedSpelling(reason)}; msbuild mode cannot resolve an SDK there");
        }

        string installRoot = PathHelper.NormalizeAbsolute(
            Path.GetDirectoryName(trustedDotnetPath) ?? string.Empty);
        if (string.IsNullOrEmpty(installRoot))
        {
            throw new BinlogReplaySetupException(
                $"the trusted dotnet path '{trustedDotnetPath}' has no parent directory; msbuild mode cannot resolve an SDK there");
        }

        return installRoot;
    }

    // Accept the existing registration only when THIS class registered it and
    // the recorded MSBuildPath lies under the trusted root. A null field means
    // another caller registered MSBuildLocator in this process before us - we
    // have no proof their instance is under the install root, so the gate
    // refuses rather than reading from a foreign MSBuild.
    private static void AssertPreviousRegistrationUnderRoot(string installRoot)
    {
        if (_registeredMSBuildPath is not null
            && PathHelper.IsUnder(_registeredMSBuildPath, installRoot))
        {
            return;
        }

        throw new BinlogReplaySetupException(
            $"MSBuild was registered by someone else in this process; cannot verify it lies under {installRoot}");
    }

    // Enumerates the SDKs the layout probes can find, filtered to those whose
    // MSBuild path lies under the trusted install root. Foreign instances
    // (a parallel dotnet install, a path the operator redirected) are dropped
    // here; the under-root filter is the security boundary.
    private static VisualStudioInstance[] QueryTrustedCandidates(string installRoot)
    {
        VisualStudioInstanceQueryOptions options = new()
        {
            DiscoveryTypes = DiscoveryType.DotNetSdk,
            WorkingDirectory = installRoot,
        };

        return [.. MSBuildLocator
            .QueryVisualStudioInstances(options)
            .Where(i => PathHelper.IsUnder(i.MSBuildPath, installRoot)),
        ];
    }

    // Picks the SDK instance to register. When `sdkVersion` is null the
    // locator takes the first instance under the install root (today's
    // behaviour, kept so callers without a trust context still work); when
    // `sdkVersion` is set the locator takes the instance whose MSBuild
    // folder name equals the pin (the SDK folder name is the exact string
    // `dotnet --version` prints, including any prerelease tag, and
    // VisualStudioInstance.Version drops the prerelease suffix so we
    // cannot match on it). Refuses by name if no candidate matches; the
    // message lists the install's folder names so the operator can see
    // which SDK the locator considered.
    private static VisualStudioInstance SelectInstance(
        VisualStudioInstance[] candidates,
        string installRoot,
        string? sdkVersion)
    {
        if (sdkVersion is null)
        {
            return candidates.FirstOrDefault()
                ?? throw new BinlogReplaySetupException(
                    $"msbuild mode needs an installed .NET SDK (under {installRoot}); none was found");
        }

        VisualStudioInstance? pinned = candidates.FirstOrDefault(c => MatchesPin(c, sdkVersion));
        if (pinned is not null)
        {
            return pinned;
        }

        string found = candidates.Length is 0
            ? "none"
            : string.Join(", ", candidates.Select(static c => $"'{Path.GetFileName(Path.TrimEndingDirectorySeparator(c.MSBuildPath))}'"));
        throw new BinlogReplaySetupException(
            $"msbuild mode is pinned to SDK {sdkVersion} (from `dotnet --version` in the build's working directory); no installed SDK under {installRoot} matched ({found})");
    }

    // Matches the pin against the candidate's MSBuild folder name. A
    // DotNetSdk instance's MSBuildPath is `<root>/sdk/<version>`, so the
    // last segment IS the SDK folder name - the exact string
    // `dotnet --version` prints, including any prerelease tag.
    // VisualStudioInstance.Version is the numeric prefix only, so it
    // cannot match a pin like `10.0.100-preview7.24405.7`; the folder
    // name is the only reliable source. Comparison is ordinal,
    // case-sensitive: the SDK install sets the folder name to the same
    // casing `dotnet --version` prints, so ordinal equals is the right
    // test (and on Windows the install layout is fixed by `dotnet` so the
    // casings always agree).
    private static bool MatchesPin(VisualStudioInstance candidate, string sdkVersion)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(candidate.MSBuildPath));
        return string.Equals(name, sdkVersion, StringComparison.Ordinal);
    }
}
