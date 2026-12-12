[assembly: CLSCompliant(false)]

namespace ViolationTestProject;

public static class Awaiter
{
    public static async Task LoadAsync()
    {
        // RCS1090: test projects must not use ConfigureAwait(false) (CA2007/MA0004/VSTHRD111 are off).
        await Task.Delay(1).ConfigureAwait(false);
    }
}
