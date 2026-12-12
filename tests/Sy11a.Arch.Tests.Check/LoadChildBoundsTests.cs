using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using Sy11a.Arch.Cli;
using Sy11a.Gate;
using static Sy11a.Arch.Tests.OfflineConsumer;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The bounds of the load child as the parent runs it (#1369 S2b review minors 1 and 3), in this process through
/// <see cref="LoadChildRunner"/>: a child that neither answers nor exits is killed at the load's deadline
/// (<see cref="LoadChildInvocation.Deadline"/>, SY-SANDBOX), and the rebuild's warm-up that runs beside the child is cancelled,
/// awaited and its failure observed on every path - a refused child and a child run that throws - so no warm-up task is left
/// running or unobserved and its failure never fails the load. The warm-up is made to fail by the console: with
/// SY11A_PHASE_TIMINGS=1 its phase line goes to the process's stderr, which these rows replace with a writer that throws on
/// that line. <c>HOME</c>, <c>XDG_CACHE_HOME</c>, <c>TMPDIR</c>, <c>PATH</c> and the switch are process wide: the class runs in the
/// non-parallel environment collection and puts every variable back. Linux only (decision 0009).
/// </summary>
[Collection(EnvironmentCollection.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class LoadChildBoundsTests : IDisposable
{
    private const string WarmupFailure = "the planted failure of the warm-up's phase line (#1369 test)";

    private readonly WarmHomeEnvironment _environment = new(PhaseTiming.SwitchVariable);

    private readonly TempDirectory _temp;

    private readonly string _tmp;

    private readonly string _sleep = System.Security.Cryptography.RandomNumberGenerator.GetInt32(4000, 9000).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public LoadChildBoundsTests()
    {
        _temp = _environment.Temp;
        _tmp = _environment.Tmp;
    }

    public void Dispose() => _environment.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Repository => _temp.Combine("repo");

    private string Started => _temp.Combine("repo", "App", "hang.started");

    // `App/App.csproj` with one source file and `target` in its project file.
    private string Consumer(string target = "")
    {
        _ = _temp.WriteFile("repo/App/Thing.cs", "namespace App\n{\n    public class Thing\n    {\n    }\n}\n");
        return _temp.WriteFile("repo/App/App.csproj", Project(target));
    }

    // A design-time target (DesignTimeBuild only, so the restore does not run it) that says it started and then sleeps for
    // more than an hour: the load child neither answers nor exits.
    private string HangingConsumer()
    {
        string target = "  <Target Name=\"Hang\" BeforeTargets=\"CoreCompile\" Condition=\"'$(DesignTimeBuild)' == 'true'\">\n"
            + "    <WriteLinesToFile File=\"$(MSBuildProjectDirectory)/hang.started\" Lines=\"started\" Overwrite=\"true\" />\n"
            + "    <Exec Command=\"sleep " + _sleep + "\" />\n"
            + "  </Target>\n";
        return Consumer(target);
    }

    // The sandbox decision with the load's packages and the restore of `project`, as SolutionLoader runs them, then the child's
    // invocation. The run's packages folder goes with the row's TMPDIR.
    private async Task<LoadChildInvocation> RestoredInvocationAsync(string project, TimeSpan? deadline)
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(Repository);
        (LoadSandboxDecision decision, ToolPackages? packages) = await RestoreRunner.DecideAsync(Repository, Token);
        Assert.True(decision.Refusal is null, decision.Refusal?.Reason);
        string directory = Path.GetDirectoryName(project)!;
        RestoreRunner.RestoreOutcome restore = await RestoreRunner.RunAsync(project, directory, Repository, globalProperties: null, decision, packages, Token);
        Assert.True(restore.Failure is null, restore.Failure?.Reason);
        return new LoadChildInvocation([project], directory, Repository, GlobalProperties: null, decision.BubblewrapPath, packages, Workspace: null, deadline);
    }

    private void AssertNoRunDirectoryLeft()
        => Assert.Empty(Directory.EnumerateDirectories(_tmp, "sy11a-arch-load-*"));

    // The processes of this host whose command line is `sleep <the row's seconds>`.
    private List<string> SleepProcesses()
    {
        byte[] wanted = Encoding.ASCII.GetBytes("sleep\0" + _sleep + "\0");
        return [.. Directory.EnumerateDirectories("/proc").Where(directory => Path.GetFileName(directory).All(static c => char.IsAsciiDigit(c)) && CommandLineIs(directory, wanted)).Select(static directory => Path.GetFileName(directory))];
    }

    // A process that ended while its command line was read is not the one sought.
    private static bool CommandLineIs(string processDirectory, byte[] wanted)
    {
        try
        {
            return File.ReadAllBytes(Path.Combine(processDirectory, "cmdline")).AsSpan().SequenceEqual(wanted);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // Minor 1: the child sleeps in its design-time build; at the (shortened) deadline its process tree is killed and the load
    // is SY-SANDBOX, long before the sleep would end; nothing of it is left running, and the run directory is gone. The base
    // commit had no deadline (the invocation has no Deadline there: the row does not compile), and the gate waited on the
    // child without end.
    [Fact]
    public async Task AChildPastTheDeadline_IsKilledAndSySandboxAsync()
    {
        LoadChildInvocation invocation = await RestoredInvocationAsync(HangingConsumer(), TimeSpan.FromSeconds(20));
        Stopwatch clock = Stopwatch.StartNew();

        LoadBatchOutcome outcome = await LoadChildRunner.RunAsync(invocation, Token);

        clock.Stop();
        LoadOutcome.Failed failure = Assert.IsType<LoadOutcome.Failed>(outcome.Failure);
        Assert.Equal(LoadOutcome.SandboxRuleId, failure.RuleId);
        Assert.Equal("the load sandbox cannot run the workspace load: the load child timed out after 20 seconds; its process tree was killed", failure.Reason);
        Assert.True(clock.Elapsed < TimeSpan.FromMinutes(3), "the deadline did not end the wait: " + clock.Elapsed.ToString("c", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Empty(outcome.Loaded);
        AssertNoRunDirectoryLeft();
        // The kill of the tree is asynchronous to the sandbox's own processes; a few seconds are plenty for the kernel.
        await Task.Delay(TimeSpan.FromSeconds(5), TimeProvider.System, Token);
        List<string> left = SleepProcesses();
        Assert.True(left.Count is 0, "the child's sleep is still running: " + string.Join(", ", left) + (File.Exists(Started) ? " (the target started)" : " (the target did not start)"));
    }

    // Minor 3, a refused child: on Linux with no bwrap the child is refused at once, while the warm-up runs; the warm-up is
    // cancelled and awaited, its failure is observed and dropped, and the refusal is the answer. On the base commit the child
    // ran unsandboxed and the warm-up's failure was rethrown out of the load.
    [Fact]
    public async Task AWarmupThatFails_BesideARefusedChild_IsObservedAndDroppedAsync()
    {
        RestoreSandboxHost.SkipUnlessLinux();
        string project = Consumer();
        LoadChildInvocation invocation = new([project], Path.GetDirectoryName(project)!, Repository, GlobalProperties: null, BubblewrapPath: null, Packages: null, Workspace: null);
        Environment.SetEnvironmentVariable(PhaseTiming.SwitchVariable, "1");

        // The warm-up may be cancelled before it starts (the child is refused within milliseconds): then it writes no line and
        // cannot fail. The row repeats until the warm-up ran and failed at least once.
        bool failed = false;
        ConcurrentQueue<Exception> unobserved = new();
        for (int attempt = 0; attempt < 5 && !failed; attempt++)
        {
            (LoadBatchOutcome outcome, bool lineWritten) = await WithThrowingWarmupLineAsync(async () => await LoadChildRunner.RunAsync(invocation, Token), unobserved);
            failed = lineWritten;
            LoadOutcome.Failed failure = Assert.IsType<LoadOutcome.Failed>(outcome.Failure);
            Assert.Equal("the load sandbox cannot run the workspace load: the load on Linux has no bwrap, and the workspace load never runs unsandboxed on Linux", failure.Reason);
        }

        Assert.True(failed, "the warm-up never ran in five loads");
        Assert.Empty(unobserved);
        AssertNoRunDirectoryLeft();
    }

    // Minor 3, a child run that throws: the caller cancels while the sandboxed child hangs. The cancellation comes out of the
    // load, and the warm-up, which finished and failed meanwhile, was awaited and observed first. On the base commit the
    // cancellation left the warm-up unawaited: its failure surfaced as an unobserved task exception.
    [Fact]
    public async Task AWarmupThatFails_BesideAChildRunThatThrows_IsObservedAsync()
    {
        LoadChildInvocation invocation = await RestoredInvocationAsync(HangingConsumer(), deadline: null);
        Environment.SetEnvironmentVariable(PhaseTiming.SwitchVariable, "1");
        ConcurrentQueue<Exception> unobserved = new();
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(Token);
        caller.CancelAfter(TimeSpan.FromSeconds(25));

        async Task<Exception?> LoadAsync()
        {
            try
            {
                _ = await LoadChildRunner.RunAsync(invocation, caller.Token);
                return null;
            }
            catch (OperationCanceledException ex)
            {
                return ex;
            }
        }

        (Exception? thrown, bool lineWritten) = await WithThrowingWarmupLineAsync(async () => await LoadAsync(), unobserved);

        Assert.True(thrown is OperationCanceledException, "the load did not end with the caller's cancellation: " + thrown);
        Assert.True(lineWritten, "the warm-up did not finish within 25 seconds, so it never failed");
        Assert.Empty(unobserved);
        AssertNoRunDirectoryLeft();
    }

    // Runs `load` with the console's stderr replaced by a writer that throws on the warm-up's phase line, then collects the
    // garbage so an unobserved faulted task raises its event; the planted failures that were unobserved go to `unobserved`.
    private static async Task<(T Result, bool LineWritten)> WithThrowingWarmupLineAsync<T>(Func<Task<T>> load, ConcurrentQueue<Exception> unobserved)
    {
        TextWriter previous = Console.Error;
        await using ThrowingWarmupWriter writer = new();
        using UnobservedRecorder recorder = new(unobserved);
        T result;
        Console.SetError(writer);
        try
        {
            result = await load();
        }
        finally
        {
            Console.SetError(previous);
        }

        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        return (result, writer.LineWritten);
    }

    // Records each unobserved task exception that holds the planted failure while it lives.
    private sealed class UnobservedRecorder : IDisposable
    {
        private readonly EventHandler<UnobservedTaskExceptionEventArgs> _handler;

        public UnobservedRecorder(ConcurrentQueue<Exception> unobserved)
        {
            _handler = (_, e) =>
            {
                if (!e.Exception.Flatten().InnerExceptions.Any(static inner => inner.Message.Contains(WarmupFailure, StringComparison.Ordinal)))
                {
                    return;
                }

                unobserved.Enqueue(e.Exception);
            };
            TaskScheduler.UnobservedTaskException += _handler;
        }

        public void Dispose() => TaskScheduler.UnobservedTaskException -= _handler;
    }

    // A stderr that drops every line and throws on the warm-up's phase line.
    private sealed class ThrowingWarmupWriter : TextWriter
    {
        private readonly StringBuilder _line = new();

        private volatile bool _lineWritten;

        public override Encoding Encoding => Encoding.UTF8;

        public bool LineWritten => _lineWritten;

        public override void Write(char value)
        {
            if (value is not '\n')
            {
                _ = _line.Append(value);
                return;
            }

            string line = _line.ToString();
            _ = _line.Clear();
            if (!line.StartsWith("phase: " + LoadPhases.Warmup + " ", StringComparison.Ordinal))
            {
                return;
            }

            _lineWritten = true;
            throw new InvalidOperationException(WarmupFailure);
        }
    }
}
