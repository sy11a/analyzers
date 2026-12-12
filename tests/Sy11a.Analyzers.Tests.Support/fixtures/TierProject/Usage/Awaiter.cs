namespace TierProject;

public static class Awaiter
{
    public static async Task LoadAsync()
    {
        // RCS1090: the test-project rules (also for test support) forbid ConfigureAwait(false).
        await Task.CompletedTask.ConfigureAwait(false);
    }
}
