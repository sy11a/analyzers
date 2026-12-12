namespace Sy11a.Lint.Tests;

/// <summary>
/// The outcomes of the scenarios that several tests of one class assert on (#864). A class's repository fixture owns one (the
/// fixture is per class): the first test that asks for a scenario arranges and runs it (after its own reset), and every later test of the class gets the same
/// outcome, so the scenario's sy11a-lint run (a restore and a full build) happens once per class instead of once per test. The tests
/// of one class run one after another, and the next test's reset changes the repository, so an outcome holds everything its tests
/// read (the run, and the files or git state captured around it), never a path to read later.
/// </summary>
public sealed class ScenarioRuns
{
    private readonly Dictionary<string, Task<object>> _outcomes = [with(StringComparer.Ordinal)];
    private readonly Lock _gate = new();

    /// <summary>
    /// The outcome of <paramref name="scenario"/>: <paramref name="arrangeAndRun"/> runs for the first caller only. A later caller
    /// whose shared run failed or was cancelled gets an exception that says so, with the original one inside.
    /// </summary>
    public async Task<T> GetAsync<T>(string scenario, Func<Task<T>> arrangeAndRun)
        where T : class
    {
        Task<object> outcome;
        bool startedHere = false;
        lock (_gate)
        {
            if (!_outcomes.TryGetValue(scenario, out Task<object>? started))
            {
                started = BoxAsync(arrangeAndRun);
                _outcomes.Add(scenario, started);
                startedHere = true;
            }

            outcome = started;
        }

        if (startedHere)
        {
            return (T)await outcome;
        }

        try
        {
            return (T)await outcome;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"the shared scenario '{scenario}' failed in an earlier test of this class", ex);
        }
    }

    private static async Task<object> BoxAsync<T>(Func<Task<T>> arrangeAndRun)
        where T : class
        => await arrangeAndRun();
}
