using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1368 C4a: the packages of a run are verified at once (EvaluateAsync through OrderedFanOut), their outcomes are recorded
/// in the packages' own order, and the run's cancellation ends the verifies still running. The verify is a fake dotnet
/// that meets the row at FIFOs of its own: it makes one and the row sees it appear (a FileSystemWatcher), and it waits on
/// it until the row writes to it, so no row sleeps to wait for a process. The gate's private root is a directory of the
/// row's own tree, one per verify (the create and resolve seams, as in PackageSignatureGateConfigSmallGroupTests).
/// </summary>
[UnsupportedOSPlatform("windows")]
[Collection(GateSeamScope.CollectionName)]
public sealed class PackageSignatureConcurrentVerifyTests : IAsyncDisposable
{
    private const string Version = "/1.0.0/";
    private const string Entry = "analyzers/dotnet/cs/A.dll";

    // The time-box of a row: a working run ends its waits at once, a broken one waits until the box cancels it.
    private static readonly TimeSpan _length = TimeSpan.FromSeconds(30);

    private readonly LinkedTree _tree = new();
    private readonly GateSeamScope _scope = new();
    private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
    private readonly CancellationTokenSource _box = TimeBox(_length);
    private readonly SignalDirectory _signals;
    private Task<PackageSignatureTrust.Cache>? _evaluation;

    // The gate's private root is a directory of the row's tree, a fresh one for each root the gate asks for (the verifies
    // run at once, each in a root of its own), and the chain is the user's own 0700 one.
    public PackageSignatureConcurrentVerifyTests()
    {
        string work = _tree.Dir("work");
        GateSeamScope.AllPathsAre(GateSeamScope.Mode0700);
        GateNuGetConfig.CreateDirectory = _ => true;
        GateNuGetConfig.ResolvePath = path => Directory.CreateDirectory(Path.Combine(work, Path.GetFileName(path))).FullName;
        _signals = new SignalDirectory(_tree.Dir("signals"));
    }

    // The run the row started.
    private Task<PackageSignatureTrust.Cache> Evaluation => _evaluation ?? throw new InvalidOperationException("the row started no run");

    // A row that failed before the run ended: the run is cancelled (its verifies are killed) and awaited, so no fake
    // outlives the row.
    public async ValueTask DisposeAsync()
    {
        if (_evaluation is { IsCompleted: false } evaluation)
        {
            await _stop.CancelAsync();
            using CancellationTokenSource box = TimeBox(_length);
            _ = await Record.ExceptionAsync(async () => await evaluation.WaitAsync(box.Token));
        }

        _signals.Dispose();
        _box.Dispose();
        _stop.Dispose();
        _scope.Dispose();
        _tree.Dispose();
    }

    private static CancellationTokenSource TimeBox(TimeSpan length)
    {
        CancellationTokenSource box = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        box.CancelAfter(length);
        return box;
    }

    private TrustRoots Trust() => new(_tree.Dir("packages"), _tree.Dir("dotnet"), "10.0.0", _tree.Dir("repo"));

    // A package of NuGet's layout: the analyzer dll and the nupkg with the same bytes, a signature entry, and an entry named
    // `marker-<id>` the fake finds in the copy it is handed (zip entry names are stored as they are).
    private string Package(string id)
    {
        string dll = _tree.WriteFile("packages/" + id + Version + Entry, id);
        using ZipArchive archive = ZipFile.Open(_tree.At("packages/" + id + Version + id + ".1.0.0.nupkg"), ZipArchiveMode.Create);
        foreach ((string name, string content) in new[] { (".signature.p7s", "not a real signature"), (Entry, id), ("marker-" + id, id) })
        {
            using StreamWriter writer = new(archive.CreateEntry(name).Open());
            writer.Write(content);
        }

        return dll;
    }

    private string FakeDotnet(string body) => FakeDotnets.Install(_tree.At("fake"), body);

    // The fake waiting on the FIFO reads a line: the write lets it go on.
    private static async Task ReleaseAsync(string fifo, CancellationToken ct)
    {
        await using FileStream stream = await Task.Run(() => new FileStream(fifo, FileMode.Open, FileAccess.Write, FileShare.ReadWrite), ct).WaitAsync(ct);
        await stream.WriteAsync("\n"u8.ToArray(), ct);
    }

    // The run over one project that loads the analyzers, under the row's stop.
    private void Start(string dotnet, params string[] analyzers)
    {
        _evaluation = PackageSignatureTrust.EvaluateAsync(
            Trust(), dotnet, [new CompiledProject("App", "net10.0", "app.sarif") { Analyzers = analyzers }], preTrustedAnalyzers: null, _stop.Token);
    }

    [Fact]
    public async Task FourPackages_AreVerifiedAtOnceAsync()
    {
        const int Count = 4;
        Assert.SkipWhen(Environment.ProcessorCount < Count, $"the host has {Environment.ProcessorCount.ToString(CultureInfo.InvariantCulture)} processors; the run verifies at most that many packages at once.");
        string[] dlls = [.. "abcd".Select(letter => Package("pkg." + letter))];
        string dotnet = FakeDotnet($$"""
            d='{{_signals.Root}}'
            /usr/bin/mkfifo "$d/t-$$" && /usr/bin/mv "$d/t-$$" "$d/go-$$"
            read line < "$d/go-$$"
            echo 'Package signature validation failed.'
            exit 1
            """);

        Start(dotnet, dlls);

        // Every verify waits on its own FIFO until all four are waiting: one after the other, the first one waits alone
        // until the time-box.
        await _signals.WhenAsync(names => names.Where(n => n.StartsWith("go-", StringComparison.Ordinal)).Skip(Count - 1).Any()).WaitAsync(_box.Token);
        foreach (string fifo in _signals.Named("go-"))
        {
            await ReleaseAsync(fifo, _box.Token);
        }

        PackageSignatureTrust.Cache cache = await Evaluation.WaitAsync(_box.Token);

        Assert.Null(cache.GateProblem());
        Assert.All(dlls, dll => Assert.Contains("signature invalid (Package signature validation failed.)", cache.DescribeUntrusted(dll, "fallback"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task TwoPackagesThatFailAtTheGate_TheFirstFinishingLast_AreReportedInTheirOwnOrderAsync()
    {
        string first = Package("pkg.a");
        string second = Package("pkg.b");
        string dotnet = FakeDotnet($$"""
            d='{{_signals.Root}}'
            if /usr/bin/grep -qF marker-pkg.a "$4"; then
              /usr/bin/mkfifo "$d/t-a" && /usr/bin/mv "$d/t-a" "$d/go-a"
              read line < "$d/go-a"
              echo 'pkg.a broke' >&2
              exit 3
            fi
            echo 'pkg.b broke' >&2
            : > "$d/b-done"
            exit 3
            """);

        Start(dotnet, first, second);
        await _signals.WhenAsync(names => names.Contains("go-a")).WaitAsync(_box.Token);

        // At once, pkg.b ends while pkg.a still waits, and pkg.a is let go only then: it finishes last. One after the
        // other (a host whose Parallelism is 1), pkg.b starts only after pkg.a, so this wait ends at its own time-box and
        // pkg.a is let go then.
        bool secondFinishedFirst;
        using (CancellationTokenSource shortBox = TimeBox(TimeSpan.FromSeconds(10)))
        {
            secondFinishedFirst = await Record.ExceptionAsync(async () => await _signals.WhenAsync(names => names.Contains("b-done")).WaitAsync(shortBox.Token)) is null;
        }

        await ReleaseAsync(_signals.At("go-a"), _box.Token);
        PackageSignatureTrust.Cache cache = await Evaluation.WaitAsync(_box.Token);

        if (NuGetSignatureVerify.Parallelism >= 2)
        {
            Assert.True(secondFinishedFirst, "pkg.b did not finish while pkg.a was still being verified: the verifies did not overlap");
        }

        ToolProblem problem = Assert.IsType<ToolProblem>(cache.GateProblem());
        Assert.Equal("SY-TRUST", problem.Id);
        int a = problem.Message.IndexOf("pkg.a broke", StringComparison.Ordinal);
        int b = problem.Message.IndexOf("pkg.b broke", StringComparison.Ordinal);
        Assert.True(a >= 0 && a < b, problem.Message);
        Assert.True(cache.HasNoVerdict(first));
        Assert.True(cache.HasNoVerdict(second));
    }

    [Fact]
    public async Task TheRunIsCancelledWhileAVerifyRuns_TheRunEndsCancelledAndTheVerifyIsGoneAsync()
    {
        string dll = Package("pkg.a");

        // The fake holds the write end of a FIFO the row reads: the read answers its end of file only once every holder
        // of the write end is gone - the fake and anything it started.
        string dotnet = FakeDotnet($$"""
            d='{{_signals.Root}}'
            /usr/bin/mkfifo "$d/t-alive" && /usr/bin/mv "$d/t-alive" "$d/alive"
            exec 3>"$d/alive"
            exec /usr/bin/sleep 300
            """);

        Start(dotnet, dll);
        await _signals.WhenAsync(names => names.Contains("alive")).WaitAsync(_box.Token);
        await using FileStream alive = await Task.Run(
            () => new FileStream(_signals.At("alive"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 1, FileOptions.Asynchronous),
            _box.Token).WaitAsync(_box.Token);
        await _stop.CancelAsync();

        // The run's own task ends cancelled; the time-box ending the wait leaves it running.
        _ = await Record.ExceptionAsync(async () => await Evaluation.WaitAsync(_box.Token));
        Assert.True(Evaluation.IsCanceled, $"the run ended {Evaluation.Status}");

        byte[] buffer = new byte[1];
        Assert.Equal(0, await alive.ReadAsync(buffer, _box.Token).AsTask().WaitAsync(_box.Token));
    }

    // The names that appear in a directory, and the waits for a condition on them.
    private sealed class SignalDirectory : IDisposable
    {
        private readonly Lock _gate = new();
        private readonly HashSet<string> _names = [with(StringComparer.Ordinal)];
        private readonly List<(Func<IReadOnlySet<string>, bool> Met, TaskCompletionSource Done)> _waits = [];
        private readonly FileSystemWatcher _watcher;
        private readonly ConcurrentQueue<string> _order = new();

        public SignalDirectory(string root)
        {
            Root = root;
            _watcher = new FileSystemWatcher(root);
            _watcher.Created += (_, e) => Add(e.Name);
            _watcher.Renamed += (_, e) => Add(e.Name);
            _watcher.EnableRaisingEvents = true;
            foreach (string entry in Directory.EnumerateFileSystemEntries(root))
            {
                Add(Path.GetFileName(entry));
            }
        }

        public string Root { get; }

        public string At(string name) => Path.Combine(Root, name);

        // The paths of the names with the prefix, in the order they appeared.
        public string[] Named(string prefix)
            => [.. _order.Where(n => n.StartsWith(prefix, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).Select(n => At(n))];

        public Task WhenAsync(Func<IReadOnlySet<string>, bool> met)
        {
            lock (_gate)
            {
                if (met(_names))
                {
                    return Task.CompletedTask;
                }

                TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _waits.Add((met, done));
                return done.Task;
            }
        }

        public void Dispose() => _watcher.Dispose();

        private void Add(string? name)
        {
            if (name is null)
            {
                return;
            }

            lock (_gate)
            {
                if (!_names.Add(name))
                {
                    return;
                }

                _order.Enqueue(name);
                for (int i = _waits.Count - 1; i >= 0; i--)
                {
                    if (_waits[i].Met(_names))
                    {
                        _ = _waits[i].Done.TrySetResult();
                        _waits.RemoveAt(i);
                    }
                }
            }
        }
    }
}
