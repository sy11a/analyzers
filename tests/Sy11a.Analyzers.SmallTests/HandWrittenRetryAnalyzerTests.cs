using System.Globalization;
using Sy11a.Analyzers.TestGate;
using Xunit;

namespace Sy11a.Analyzers.SmallTests;

/// <summary>
/// SYT0008 in process: a loop that runs an action again after it failed, against the loops that only poll or work per item.
/// </summary>
public sealed class HandWrittenRetryAnalyzerTests
{
    private const string CatchAndLoop = """
        public static class Retry
        {
            private static Task<int> RunAsync() => Task.FromResult(1);

            public static async Task<int> GoAsync()
            {
                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        return await RunAsync();
                    }
                    catch (IOException) when (attempt < 10)
                    {
                    }
                }
            }
        }
        """;

    private static async Task<TestGateAnalyzerHarness.Finding> SingleAsync(string source) =>
        Assert.Single(await TestGateAnalyzerHarness.AnalyzeAsync(new HandWrittenRetryAnalyzer(), source, TestGateAnalyzerHarness.TestProject()));

    [Fact]
    public async Task CatchAndLoopAroundACall_IsReportedAtTheLoopKeywordAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync(CatchAndLoop);

        Assert.Equal("SYT0008", finding.Id);
        Assert.Equal(7, finding.Line);
        Assert.Contains("This for loop", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CatchAndLoop_IsReportedInTestSupportTooAsync()
    {
        TestGateAnalyzerHarness.Finding finding = Assert.Single(await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), CatchAndLoop, TestGateAnalyzerHarness.TestSupport()));

        Assert.Equal("SYT0008", finding.Id);
    }

    [Fact]
    public async Task CatchAndLoop_IsNotReportedOutsideATestProjectAsync()
    {
        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), CatchAndLoop, TestGateAnalyzerHarness.NotATestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task CatchThatContinues_IsReportedAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        try
                        {
                            Run();
                            return;
                        }
                        catch
                        {
                            continue;
                        }
                    }
                }
            }
            """);

        Assert.Equal(7, finding.Line);
    }

    [Fact]
    public async Task CatchFilterThatReadsTheCounter_IsReportedEvenWhenTheHandlerLeavesAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static int Go()
                {
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        try
                        {
                            Run();
                        }
                        catch (IOException) when (attempt == 2)
                        {
                            return -1;
                        }
                    }

                    return 0;
                }
            }
            """);

        Assert.Equal("SYT0008", finding.Id);
    }

    [Fact]
    public async Task ReRunOfTheCallTheConditionTests_IsReportedAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static Task<int> EvaluateAsync() => Task.FromResult(1);

                public static async Task GoAsync()
                {
                    int cache = await EvaluateAsync();
                    for (int attempt = 1; attempt < 10 && cache < 0; attempt++)
                    {
                        await Task.Delay(100);
                        cache = await EvaluateAsync();
                    }
                }
            }
            """);

        Assert.Equal(8, finding.Line);
    }

    [Fact]
    public async Task PrimingReadLoopThatCopiesWhatItRead_IsNotReportedAsync()
    {
        const string Source = """
            public static class Reader
            {
                private static long Read(int fd, byte[] buffer, int chunk) => 0;

                private static void Copy(byte[] buffer, byte[] piece, int count)
                {
                }

                public static void Go(int fd, byte[] buffer, byte[] piece, int chunk)
                {
                    long got = Read(fd, buffer, chunk);
                    while (got > 0)
                    {
                        Copy(buffer, piece, (int)got);
                        got = Read(fd, buffer, chunk);
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    // Pins: both x and y are condition locals and the body reads only y. y is the OTHER
    // condition local, which the re-run does not produce, so the retry stays a finding.
    [Fact]
    public async Task RerunLoopWhoseBodyReadsOnlyTheOtherConditionLocal_IsReportedAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static int Read() => 0;

                private static void Log(int value)
                {
                }

                public static void Go()
                {
                    int x = Read();
                    int y = 0;
                    while (x > 0 && y < 3)
                    {
                        Log(y);
                        y++;
                        x = Read();
                    }
                }
            }
            """);

        Assert.Equal("SYT0008", finding.Id);
    }

    // Pins: the progress local a must not hide the retry on the flag b (progress local first).
    [Fact]
    public async Task ProgressLocalBesideRetryFlag_ProgressDeclaredFirst_IsReportedAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static string? Read() => null;

                private static bool TryX() => true;

                private static void Use(string value)
                {
                }

                public static void Go()
                {
                    string? a = Read();
                    bool b = TryX();
                    while (a != null && !b)
                    {
                        Use(a);
                        b = TryX();
                        a = Read();
                    }
                }
            }
            """);

        Assert.Equal("SYT0008", finding.Id);
    }

    // Pins: the progress local a must not hide the retry on the flag b (flag declared first).
    [Fact]
    public async Task ProgressLocalBesideRetryFlag_FlagDeclaredFirst_IsReportedAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static string? Read() => null;

                private static bool TryX() => true;

                private static void Use(string value)
                {
                }

                public static void Go()
                {
                    bool b = TryX();
                    string? a = Read();
                    while (a != null && !b)
                    {
                        Use(a);
                        b = TryX();
                        a = Read();
                    }
                }
            }
            """);

        Assert.Equal("SYT0008", finding.Id);
    }

    // Pins: the paging shape; the body consumes the batch through the nested loop.
    [Fact]
    public async Task PagingLoopThatConsumesTheBatchInANestedLoop_IsNotReportedAsync()
    {
        const string Source = """
            public static class Paging
            {
                private static List<int> ReadBatch() => new List<int>();

                public static void Go(List<int> rows)
                {
                    var batch = ReadBatch();
                    while (batch.Count > 0)
                    {
                        foreach (var row in batch)
                        {
                            rows.Add(row);
                        }
                        batch = ReadBatch();
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task ReadLineLoopThatUsesTheLine_IsNotReportedAsync()
    {
        const string Source = """
            public static class Lines
            {
                private static void Use(string line)
                {
                }

                public static void Go(StringReader reader)
                {
                    string? line = reader.ReadLine();
                    while (line != null)
                    {
                        Use(line);
                        line = reader.ReadLine();
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task PlainRetryThatOnlyReassignsTheFlag_IsReportedAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static bool TryX() => true;

                public static void Go()
                {
                    bool ok = TryX();
                    while (!ok)
                    {
                        ok = TryX();
                    }
                }
            }
            """);

        Assert.Equal(8, finding.Line);
    }

    // Known false negative: the body reads the flag it waits for, so the narrowing takes
    // it for a progress loop and a retry that logs the status is missed. This pins
    // today's behaviour, not the wanted one; the #1045 checklist item tracks the gap.
    [Fact]
    public async Task RetryThatLogsTheStatusItWaitsFor_IsNotReportedYetAsync()
    {
        const string Source = """
            public static class Retry
            {
                private enum Status
                {
                    Ok,
                    Failed,
                }

                private static Status Try() => Status.Ok;

                private static void Log(Status status)
                {
                }

                public static void Go()
                {
                    Status status = Try();
                    while (status != Status.Ok)
                    {
                        Log(status);
                        status = Try();
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task RetryWhoseLambdaReadsTheFlag_IsReportedAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static bool TryX() => true;

                public static void Go()
                {
                    bool ok = TryX();
                    while (!ok)
                    {
                        Action log = () => Console.WriteLine(ok);
                        log();
                        ok = TryX();
                    }
                }
            }
            """);

        Assert.Equal(8, finding.Line);
    }

    [Fact]
    public async Task DelegateParameterInvokedEachIteration_IsReportedAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                public static void Go(Action action)
                {
                    for (int i = 0; i < 3; i++)
                    {
                        action();
                    }
                }
            }
            """);

        Assert.Equal(5, finding.Line);
    }

    [Fact]
    public async Task DoWhileForm_IsReportedAsADoLoopAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    int failures = 0;
                    do
                    {
                        try
                        {
                            Run();
                            return;
                        }
                        catch (IOException)
                        {
                            failures++;
                        }
                    }
                    while (failures < 3);
                }
            }
            """);

        Assert.Equal(8, finding.Line);
        Assert.Contains("This do loop", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhileTrueForm_IsReportedAsAWhileLoopAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    while (true)
                    {
                        try
                        {
                            Run();
                            return;
                        }
                        catch (IOException)
                        {
                        }
                    }
                }
            }
            """);

        Assert.Equal(7, finding.Line);
        Assert.Contains("This while loop", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeadlinePollingWithOnlyReadsAndADelay_IsNotReportedAsync()
    {
        const string Source = """
            public static class Poll
            {
                public static async Task WaitAsync(string path)
                {
                    DateTime deadline = DateTime.UtcNow.AddSeconds(5);
                    while (!File.Exists(path) && DateTime.UtcNow < deadline)
                    {
                        await Task.Delay(25);
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task CounterPollingWithAPureRead_IsNotReportedAsync()
    {
        const string Source = """
            public static class Poll
            {
                private static bool CanaryAlive(int c) => c < 100;

                public static async Task WaitAsync()
                {
                    bool alive = true;
                    for (int c = 0; c < 40 && alive; c++)
                    {
                        alive = CanaryAlive(c);
                        if (alive)
                        {
                            await Task.Delay(25);
                        }
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task AssertOnEveryIteration_IsNotReportedAsync()
    {
        const string Source = """
            public static class Poll
            {
                private static void Check(bool condition) { }

                public static void Go(string path)
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Check(File.Exists(path));
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task CatchThatRethrows_IsNotReportedAsync()
    {
        const string Source = """
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        try
                        {
                            Run();
                        }
                        catch (IOException)
                        {
                            Console.WriteLine("failed");
                            throw;
                        }
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task CatchThatBreaksOrReturns_IsNotReportedAsync()
    {
        const string Source = """
            public static class Retry
            {
                private static void Run() { }

                public static void Break()
                {
                    while (true)
                    {
                        try
                        {
                            Run();
                        }
                        catch (IOException)
                        {
                            break;
                        }
                    }
                }

                public static bool Return()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        try
                        {
                            Run();
                        }
                        catch (IOException)
                        {
                            return false;
                        }
                    }

                    return true;
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task ForeachWithATryAroundAPerItemCall_IsNotReportedAsync()
    {
        const string Source = """
            public static class Items
            {
                private static void Process(string file) { }

                public static void Go(string[] files)
                {
                    foreach (string file in files)
                    {
                        try
                        {
                            Process(file);
                        }
                        catch (IOException)
                        {
                        }
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task PerItemDelegateCall_IsNotReportedAsync()
    {
        const string Source = """
            public static class Items
            {
                public static void Go(string[] cases, Action<string> check)
                {
                    foreach (string c in cases)
                    {
                        check(c);
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task MeasurementLoopCommittingAStateBuiltFromTheCounter_IsNotReportedAsync()
    {
        const string Source = """
            public static class Measure
            {
                public sealed class Store
                {
                    public Task CommitAsync(Dictionary<string, string> state) => Task.CompletedTask;
                }

                public static async Task<int> GoAsync(Store store, int n)
                {
                    int committed = 0;
                    int busy = 0;
                    for (int i = 0; i < n; i++)
                    {
                        var state = new Dictionary<string, string>
                        {
                            ["i"] = i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        };
                        try
                        {
                            await store.CommitAsync(state);
                            committed++;
                        }
                        catch (InvalidOperationException)
                        {
                            busy++;
                        }
                    }

                    return committed + busy;
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task RetryWhoseCallReadsALocalNotComputedFromTheCounter_IsReportedAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static string Build() => "x";

                private static Task Send(string payload) => Task.CompletedTask;

                public static async Task GoAsync()
                {
                    for (int attempt = 1; attempt <= 3; attempt++)
                    {
                        var payload = Build();
                        try
                        {
                            await Send(payload);
                            return;
                        }
                        catch (IOException)
                        {
                        }
                    }
                }
            }
            """);

        Assert.Equal("SYT0008", finding.Id);
    }

    [Fact]
    public async Task CallReadingALocalTwoStepsFromTheCounter_IsNotReportedAsync()
    {
        const string Source = """
            public static class Items
            {
                private static void Do(int value) { }

                public static void Go(int n)
                {
                    for (int i = 0; i < n; i++)
                    {
                        var a = i;
                        var b = a + 1;
                        try
                        {
                            Do(b);
                        }
                        catch (IOException)
                        {
                        }
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task InnerRetryLoop_IsReportedOnceAtTheInnerLoopAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Process(string item) { }

                public static void Go(string[] items)
                {
                    foreach (string item in items)
                    {
                        for (int attempt = 1; attempt < 5; attempt++)
                        {
                            try
                            {
                                Process(item);
                                break;
                            }
                            catch (IOException)
                            {
                            }
                        }
                    }
                }
            }
            """);

        Assert.Equal(9, finding.Line);
        Assert.Contains("This for loop", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExtractedHelperDeclaredAfterTheLoop_IsReportedNamingTheCalleeAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Attempt();
                    }
                }

                private static void Attempt()
                {
                    try
                    {
                        Run();
                    }
                    catch (IOException)
                    {
                    }
                }
            }
            """);

        Assert.Equal("SYT0008", finding.Id);
        Assert.Equal(7, finding.Line);
        Assert.Contains("This for loop", finding.Message, StringComparison.Ordinal);
        Assert.Contains("'Attempt' swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExtractedHelperDeclaredBeforeTheLoop_IsReportedNamingTheCalleeAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                private static void Attempt()
                {
                    try
                    {
                        Run();
                    }
                    catch (IOException)
                    {
                    }
                }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Attempt();
                    }
                }
            }
            """);

        Assert.Equal(18, finding.Line);
        Assert.Contains("'Attempt' swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PartialMethodHelperThatSwallows_IsReportedNamingTheCalleeAsync()
    {
        // Guards the partial-method callee: the loop calls the declaration, the body is the implementation part.
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static partial class Retry
            {
                private static void Run() { }

                private static partial void Attempt();

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Attempt();
                    }
                }

                private static partial void Attempt()
                {
                    try
                    {
                        Run();
                    }
                    catch (IOException)
                    {
                    }
                }
            }
            """);

        Assert.Equal(9, finding.Line);
        Assert.Contains("'Attempt' swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GenericHelperThatSwallows_IsReportedNamingTheCalleeAsync()
    {
        // Guards the generic callee: the call binds to a constructed method, the body belongs to the definition.
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Attempt<int>(5);
                    }
                }

                private static void Attempt<T>(T value)
                {
                    try
                    {
                        Run();
                    }
                    catch (IOException)
                    {
                    }
                }
            }
            """);

        Assert.Equal(7, finding.Line);
        Assert.Contains("'Attempt' swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LocalFunctionThatSwallowsInTheLoopBody_IsReportedNamingTheLocalFunctionAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Attempt();
                    }

                    void Attempt()
                    {
                        try
                        {
                            Run();
                        }
                        catch (IOException)
                        {
                        }
                    }
                }
            }
            """);

        Assert.Equal(7, finding.Line);
        Assert.Contains("'Attempt' swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LambdaThatSwallowsInvokedInTheLoopBody_IsReportedNamingTheLambdaAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    Action attempt = () =>
                    {
                        try
                        {
                            Run();
                        }
                        catch (IOException)
                        {
                        }
                    };

                    for (int i = 0; i < 3; i++)
                    {
                        attempt();
                    }
                }
            }
            """);

        Assert.Equal(18, finding.Line);
        Assert.Contains("'the lambda' swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TwoLevelChainToASwallowingHelper_IsNotReportedAsync()
    {
        const string Source = """
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Outer();
                    }
                }

                private static void Outer() => Inner();

                private static void Inner()
                {
                    try
                    {
                        Run();
                    }
                    catch (IOException)
                    {
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task MetadataCalleeInTheLoopBody_IsNotReportedAsync()
    {
        const string Source = """
            public static class Retry
            {
                public static void Go(string path)
                {
                    for (int i = 0; i < 3; i++)
                    {
                        File.Delete(path);
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task HelperWhoseCatchRethrows_IsNotReportedAsync()
    {
        const string Source = """
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Attempt();
                    }
                }

                private static void Attempt()
                {
                    try
                    {
                        Run();
                    }
                    catch (IOException)
                    {
                        throw;
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task InlineTryCatchInTheLoopBody_KeepsTheInlineMessageAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        try
                        {
                            Run();
                        }
                        catch (IOException)
                        {
                        }
                    }
                }
            }
            """);

        Assert.Equal(7, finding.Line);
        Assert.Contains("runs the action again after a failure", finding.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: remove the cause of the failure", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HelperThatDoesNotSwallow_IsNotReportedAsync()
    {
        const string Source = """
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Attempt();
                    }
                }

                private static void Attempt() => Run();
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task HelperWhoseSwallowSitsInsideAUsing_IsNotReportedAsync()
    {
        const string Source = """
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Attempt();
                    }
                }

                private static void Attempt()
                {
                    using (var stream = new MemoryStream())
                    {
                        try
                        {
                            Run();
                        }
                        catch (IOException)
                        {
                        }
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task HelperThatSwallowsACancellation_IsNotReportedAsync()
    {
        const string Source = """
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Attempt();
                    }
                }

                private static void Attempt()
                {
                    try
                    {
                        Run();
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task HelperWithACatchAllThatSwallows_IsReportedNamingTheCalleeAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Attempt();
                    }
                }

                private static void Attempt()
                {
                    try
                    {
                        Run();
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            """);

        Assert.Equal(7, finding.Line);
        Assert.Contains("This for loop", finding.Message, StringComparison.Ordinal);
        Assert.Contains("'Attempt' swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TryHelperThatSwallowsAndReturnsFalse_IsReportedNamingTheCalleeAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        if (TryAttempt())
                        {
                            break;
                        }
                    }
                }

                private static bool TryAttempt()
                {
                    try
                    {
                        Run();
                        return true;
                    }
                    catch (IOException)
                    {
                        return false;
                    }
                }
            }
            """);

        Assert.Equal(7, finding.Line);
        Assert.Contains("'TryAttempt' swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TryHelperWhoseCatchRethrows_IsNotReportedAsync()
    {
        const string Source = """
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        if (TryAttempt())
                        {
                            break;
                        }
                    }
                }

                private static bool TryAttempt()
                {
                    try
                    {
                        Run();
                        return true;
                    }
                    catch (IOException)
                    {
                        throw;
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task TryHelperWhoseFalseEndsTheLoop_IsNotReportedAsync()
    {
        const string Source = """
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    while (true)
                    {
                        if (!TryAttempt())
                        {
                            return;
                        }
                    }
                }

                private static bool TryAttempt()
                {
                    try
                    {
                        Run();
                        return true;
                    }
                    catch (IOException)
                    {
                        return false;
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task WhileNotTryHelperThatSwallows_IsReportedAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    while (!TryAttempt())
                    {
                        Run();
                    }
                }

                private static bool TryAttempt()
                {
                    try
                            {
                                Run();
                                return true;
                            }
                            catch (IOException)
                            {
                                return false;
                            }
                }
            }
            """);

        Assert.Contains("'TryAttempt' swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ForConditionNotTryHelperThatSwallows_IsReportedAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (; !TryAttempt();)
                    {
                        Run();
                    }
                }

                private static bool TryAttempt()
                {
                    try
                            {
                                Run();
                                return true;
                            }
                            catch (IOException)
                            {
                                return false;
                            }
                }
            }
            """);

        Assert.Contains("'TryAttempt' swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DoWhileNotTryHelperThatSwallows_IsReportedAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    do
                    {
                        Run();
                    }
                    while (!TryAttempt());
                }

                private static bool TryAttempt()
                {
                    try
                            {
                                Run();
                                return true;
                            }
                            catch (IOException)
                            {
                                return false;
                            }
                }
            }
            """);

        Assert.Contains("'TryAttempt' swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhileTryHelperThatSwallows_IsNotReportedAsync()
    {
        const string Source = """
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    while (TryAttempt())
                    {
                        Run();
                    }
                }

                private static bool TryAttempt()
                {
                    try
                            {
                                Run();
                                return true;
                            }
                            catch (IOException)
                            {
                                return false;
                            }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task ConfigureAwaitInAnIfCondition_IsReportedAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static async Task GoAsync()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        if (!await TryAttemptAsync().ConfigureAwait(false))
                        {
                            continue;
                        }

                        break;
                    }
                }

                private static async Task<bool> TryAttemptAsync()
                {
                    await Task.Yield();
                    try
                            {
                                Run();
                                return true;
                            }
                            catch (IOException)
                            {
                                return false;
                            }
                }
            }
            """);

        Assert.Contains("'TryAttemptAsync' swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DiscardedConfigureAwait_IsReportedAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static async Task GoAsync()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        await TryAttemptAsync().ConfigureAwait(false);
                    }
                }

                private static async Task<bool> TryAttemptAsync()
                {
                    await Task.Yield();
                    try
                            {
                                Run();
                                return true;
                            }
                            catch (IOException)
                            {
                                return false;
                            }
                }
            }
            """);

        Assert.Contains("'TryAttemptAsync' swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DiscardedTryHelperCall_IsReportedAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        TryAttempt();
                    }
                }

                private static bool TryAttempt()
                {
                    try
                            {
                                Run();
                                return true;
                            }
                            catch (IOException)
                            {
                                return false;
                            }
                }
            }
            """);

        Assert.Contains("'TryAttempt' swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AwaitedTryHelperAsync_IsReportedAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static async Task GoAsync()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        if (await TryAttemptAsync())
                        {
                            break;
                        }
                    }
                }

                private static async Task<bool> TryAttemptAsync()
                {
                    await Task.Yield();
                    try
                            {
                                Run();
                                return true;
                            }
                            catch (IOException)
                            {
                                return false;
                            }
                }
            }
            """);

        Assert.Contains("'TryAttemptAsync' swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NotTryHelperThatContinues_IsReportedAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        if (!TryAttempt())
                        {
                            continue;
                        }

                        break;
                    }
                }

                private static bool TryAttempt()
                {
                    try
                            {
                                Run();
                                return true;
                            }
                            catch (IOException)
                            {
                                return false;
                            }
                }
            }
            """);

        Assert.Contains("'TryAttempt' swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TryHelperWithACatchAll_IsReportedAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        if (TryAttempt())
                        {
                            break;
                        }
                    }
                }

                private static bool TryAttempt()
                {
                    try
                            {
                                Run();
                                return true;
                            }
                            catch
                            {
                                return false;
                            }
                }
            }
            """);

        Assert.Contains("'TryAttempt' swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LocalFunctionTryHelper_IsReportedAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        if (TryLocal())
                        {
                            break;
                        }
                    }

                    bool TryLocal()
                    {
                        try
                                {
                                    Run();
                                    return true;
                                }
                                catch (IOException)
                                {
                                    return false;
                                }
                    }
                }
            }
            """);

        Assert.Contains("'TryLocal' swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TryHelperWithoutACatch_IsNotReportedAsync()
    {
        const string Source = """
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        if (TryAttempt())
                        {
                            break;
                        }
                    }
                }

                private static bool TryAttempt()
                {
                    Run();
                    return true;
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task TryHelperThatReturnsFalseOnACancellation_IsNotReportedAsync()
    {
        const string Source = """
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        if (TryAttempt())
                        {
                            break;
                        }
                    }
                }

                private static bool TryAttempt()
                {
                    try
                    {
                        Run();
                        return true;
                    }
                    catch (OperationCanceledException)
                    {
                        return false;
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public void RuleText_NamesTheBanAndTheSmallTierLimit()
    {
        Microsoft.CodeAnalysis.DiagnosticDescriptor rule = Assert.Single(new HandWrittenRetryAnalyzer().SupportedDiagnostics);
        string description = rule.Description.ToString(CultureInfo.InvariantCulture);

        Assert.Contains("R-005", description, StringComparison.Ordinal);
        Assert.Contains("never a small one", description, StringComparison.Ordinal);
        Assert.Contains("small", rule.MessageFormat.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task HelperThatSwallowsACancellationBesideARealFailure_IsReportedNamingTheCalleeAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Attempt();
                    }
                }

                private static void Attempt()
                {
                    try
                    {
                        Run();
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (IOException)
                    {
                    }
                }
            }
            """);

        Assert.Equal(7, finding.Line);
        Assert.Contains("This for loop", finding.Message, StringComparison.Ordinal);
        Assert.Contains("'Attempt' swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HelperCalledWithTheIterationVariable_IsNotReportedAsync()
    {
        // The call reads the iteration variable: it works a different item each round,
        // so the swallow in the callee is per-item handling, as a catch around it would be.
        const string Source = """
            public static class Items
            {
                private static void Run(string file) { }

                public static void Go(string[] files)
                {
                    foreach (string file in files)
                    {
                        Process(file);
                    }
                }

                private static void Process(string file)
                {
                    try
                    {
                        Run(file);
                    }
                    catch (IOException)
                    {
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task DelegateHeldInAFieldThatSwallows_IsReportedNamingTheLambdaAsync()
    {
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static Action _attempt = () => { };
                private static void Run() { }

                public static void Go()
                {
                    _attempt = () =>
                    {
                        try
                        {
                            Run();
                        }
                        catch (IOException)
                        {
                        }
                    };

                    for (int i = 0; i < 3; i++)
                    {
                        _attempt();
                    }
                }
            }
            """);

        Assert.Equal(19, finding.Line);
        Assert.Contains("This for loop", finding.Message, StringComparison.Ordinal);
        Assert.Contains("'the lambda' swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HelperWhoseSwallowSitsInsideABranch_IsNotReportedAsync()
    {
        const string Source = """
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Attempt(true);
                    }
                }

                private static void Attempt(bool enabled)
                {
                    if (enabled)
                    {
                        try
                        {
                            Run();
                        }
                        catch (IOException)
                        {
                        }
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task HelperWhoseSwallowSitsInsideAnotherTry_IsNotReportedAsync()
    {
        const string Source = """
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Attempt();
                    }
                }

                private static void Attempt()
                {
                    try
                    {
                        try
                        {
                            Run();
                        }
                        catch (IOException)
                        {
                        }
                    }
                    finally
                    {
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task HelperWithAUsingDeclarationBeforeTheTry_IsReportedNamingTheCalleeAsync()
    {
        // The declaration is not the try, and the try is still a statement of the body:
        // the rule is the position of the try, not the presence of a using.
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Attempt();
                    }
                }

                private static void Attempt()
                {
                    using var stream = new MemoryStream();
                    try
                    {
                        Run();
                    }
                    catch (IOException)
                    {
                    }
                }
            }
            """);

        Assert.Equal(7, finding.Line);
        Assert.Contains("This for loop", finding.Message, StringComparison.Ordinal);
        Assert.Contains("'Attempt' swallows", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HelperThatSwallowsATaskCanceledException_IsNotReportedAsync()
    {
        // A derived cancellation type: the symbol check reaches the framework type
        // through the base types. The StopException and alias rows below are the
        // rows that catch a revert of that check; this one documents the shape.
        const string Source = """
            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Attempt();
                    }
                }

                private static void Attempt()
                {
                    try
                    {
                        Run();
                    }
                    catch (TaskCanceledException)
                    {
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task HelperThatSwallowsAConsumerTypeDerivedFromTheCancellation_IsNotReportedAsync()
    {
        // Same pin as the TaskCanceledException row, for a type of the consumer.
        const string Source = """
            public sealed class StopException : OperationCanceledException { }

            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Attempt();
                    }
                }

                private static void Attempt()
                {
                    try
                    {
                        Run();
                    }
                    catch (StopException)
                    {
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task HelperThatSwallowsAnAliasOfTheCancellation_IsNotReportedAsync()
    {
        // The alias binds to the framework type, and the binding decides, not the name.
        const string Source = """
            using Canceled = System.OperationCanceledException;

            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Attempt();
                    }
                }

                private static void Attempt()
                {
                    try
                    {
                        Run();
                    }
                    catch (Canceled)
                    {
                    }
                }
            }
            """;

        TestGateAnalyzerHarness.Finding[] findings = await TestGateAnalyzerHarness.AnalyzeAsync(
            new HandWrittenRetryAnalyzer(), Source, TestGateAnalyzerHarness.TestProject());

        Assert.Empty(findings);
    }

    [Fact]
    public async Task HelperThatSwallowsAConsumerTypeNamedOperationCanceledException_IsReportedAsync()
    {
        // A consumer type of the same simple name in its own namespace is no
        // cancellation: the check compares the symbol, not the written name, so
        // a fallback to a name match would swallow a real failure (this row).
        TestGateAnalyzerHarness.Finding finding = await SingleAsync("""
            namespace Contoso
            {
                public sealed class OperationCanceledException : Exception { }
            }

            public static class Retry
            {
                private static void Run() { }

                public static void Go()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Attempt();
                    }
                }

                private static void Attempt()
                {
                    try
                    {
                        Run();
                    }
                    catch (Contoso.OperationCanceledException)
                    {
                    }
                }
            }
            """);

        Assert.Equal("SYT0008", finding.Id);
        Assert.Contains("This for loop", finding.Message, StringComparison.Ordinal);
        Assert.Contains("'Attempt' swallows", finding.Message, StringComparison.Ordinal);
    }
}
