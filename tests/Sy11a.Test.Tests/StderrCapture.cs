namespace Sy11a.Test.Tests;

// Runs an action with Console.Error redirected to a string. Callers sit in the "Console" collection, so no
// other test writes to the console while the redirect is in place.
internal static class StderrCapture
{
    public static async Task<(T Result, string Stderr)> RunAsync<T>(Func<Task<T>> action)
    {
        TextWriter original = Console.Error;
        await using StringWriter captured = new();
        Console.SetError(captured);
        try
        {
            T result = await action();
            return (result, captured.ToString());
        }
        finally
        {
            Console.SetError(original);
        }
    }
}
