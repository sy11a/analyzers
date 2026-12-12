namespace Sy11a.Arch.Cli;

// The outcome of the jscpd install step: success with the cache-resident executable path,
// or failure with a `FailureMessage` carrying the brief's hint (asset URL, expected hash,
// cache path, plus the `rm`/`del` command for a mismatching cached file).
internal sealed record JscpdInstallResult(bool Succeeded, string ExecutablePath, JscpdPlatform? Platform, string? FailureMessage)
{
    public static JscpdInstallResult Ok(JscpdPlatform platform, string executablePath)
        => new(Succeeded: true, ExecutablePath: executablePath, Platform: platform, FailureMessage: null);

    public static JscpdInstallResult Fail(string failureMessage)
        => new(Succeeded: false, ExecutablePath: string.Empty, Platform: null, FailureMessage: failureMessage);
}