[assembly: CLSCompliant(false)]

namespace ViolationConfigureAwait;

public static class Awaiter
{
    public static async Task LoadAsync()
    {
        // CA2007: library code must use ConfigureAwait(false).
        await Task.Delay(1);
    }
}
