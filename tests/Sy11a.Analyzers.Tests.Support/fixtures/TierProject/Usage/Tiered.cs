using System.Diagnostics;

namespace TierProject;

// Every line that a tier list bans carries `banned:<tier>` (the lowest tier that bans it); the lint-free
// TimeProvider overload carries `allowed`. The tests read the markers to know which lines RS0030 must report.
public static class Tiered
{
    public static object Client() => new HttpClient(); // banned:small
    public static DateTime Now() => DateTime.UtcNow; // banned:small
    public static string? Variable() => Environment.GetEnvironmentVariable("HOME"); // banned:small
    public static void Sleep() => Thread.Sleep(1); // banned:small
    public static Task DelayAsync() => Task.Delay(1); // banned:small
    public static void ChangeDirectory() => Directory.SetCurrentDirectory("/"); // banned:small
    public static Process? Start() => Process.Start("true"); // banned:medium
    public static ProcessStartInfo Info() => new("true"); // banned:medium
    public static Task AllowedDelayAsync() => Task.Delay(TimeSpan.Zero, new ManualTimeProvider()); // allowed
}

public sealed class ManualTimeProvider : TimeProvider
{
}
