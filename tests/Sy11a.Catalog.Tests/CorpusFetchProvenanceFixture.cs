using Sy11a.Gate.ProcessTests;

namespace Sy11a.Catalog.Tests;

/// <summary>
/// The hosts of the corpus fetch provenance rows (#913, #933): one <see cref="HttpsGitServer"/> on loopback serving
/// <c>good.git</c> (the corpus host's repository: <see cref="Initial"/>, then <see cref="Pushed"/> on <c>main</c>) and
/// <c>evil.git</c> (<see cref="Evil"/>, a commit no corpus entry pins), and a <c>seed.git</c> outside the served root
/// holding <see cref="Initial"/> alone, which every row clones its corpus clone from. The test CA is trusted through the
/// global git config <c>.gitconfig</c> under <see cref="Home"/> (<c>http.sslCAInfo</c>), the operator's own channel: the
/// fetch reads the global config in <c>$HOME</c> alone (#1446). Nothing of the gate is switched for the test.
/// </summary>
public sealed class CorpusFetchProvenanceFixture : IAsyncLifetime
{
    private readonly TempDirectory _temp = new();

    private HttpsGitServer? _server;

    internal HttpsGitServer Server => _server!;

    internal string Initial { get; private set; } = string.Empty;

    internal string Pushed { get; private set; } = string.Empty;

    internal string PushedTree { get; private set; } = string.Empty;

    internal string Evil { get; private set; } = string.Empty;

    internal string SeedRepository => _temp.Combine("seed.git");

    internal string Home => _temp.Combine("home");

    internal string CaFile => _temp.Combine("ca.pem");

    internal string GoodUrl => Server.UrlOf("good.git");

    internal string EvilUrl => Server.UrlOf("evil.git");

    public async ValueTask InitializeAsync()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        string served = Directory.CreateDirectory(_temp.Combine("served")).FullName;

        (string goodWork, string initial) = await HostileRepository.CreateCommittedAsync(_temp.Path, "good-work", token);
        Initial = initial;
        _ = await HostileRepository.SetUpAsync(_temp.Path, token, "clone", "--quiet", "--bare", goodWork, Path.Combine(served, "good.git"));
        _ = await HostileRepository.SetUpAsync(_temp.Path, token, "clone", "--quiet", "--bare", goodWork, SeedRepository);
        await File.WriteAllTextAsync(Path.Combine(goodWork, "c.txt"), "pushed\n", token);
        _ = await HostileRepository.SetUpAsync(goodWork, token, "add", "c.txt");
        _ = await HostileRepository.SetUpAsync(goodWork, token, "commit", "--quiet", "-m", "pushed");
        Pushed = await HostileRepository.SetUpAsync(goodWork, token, "rev-parse", "HEAD");
        PushedTree = await HostileRepository.SetUpAsync(goodWork, token, "rev-parse", "HEAD^{tree}");
        _ = await HostileRepository.SetUpAsync(goodWork, token, "push", "--quiet", Path.Combine(served, "good.git"), "main");

        (string evilWork, _) = await HostileRepository.CreateCommittedAsync(_temp.Path, "evil-work", token);
        await File.WriteAllTextAsync(Path.Combine(evilWork, "c.txt"), "swapped\n", token);
        _ = await HostileRepository.SetUpAsync(evilWork, token, "add", "c.txt");
        _ = await HostileRepository.SetUpAsync(evilWork, token, "commit", "--quiet", "-m", "evil");
        Evil = await HostileRepository.SetUpAsync(evilWork, token, "rev-parse", "HEAD");
        _ = await HostileRepository.SetUpAsync(_temp.Path, token, "clone", "--quiet", "--bare", evilWork, Path.Combine(served, "evil.git"));

        string caFile = CaFile;
        _server = HttpsGitServer.Start(served, caFile);
        _ = _temp.WriteFile(Path.Combine("home", ".gitconfig"), CaConfig + "\n");
    }

    // The global config section that trusts the test CA.
    internal string CaConfig => "[http]\n\tsslCAInfo = " + CaFile;

    public ValueTask DisposeAsync()
    {
        _server?.Dispose();
        _temp.Dispose();
        return ValueTask.CompletedTask;
    }
}
