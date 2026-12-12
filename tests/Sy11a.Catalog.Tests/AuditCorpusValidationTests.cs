namespace Sy11a.Catalog.Tests;

[Trait("Category", "EndToEnd")]
public sealed class AuditCorpusValidationTests : IAsyncDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly AuditFixture _helper = new();

    public async ValueTask DisposeAsync()
    {
        _temp.Dispose();
        await _helper.DisposeAsync();
    }

    private async Task<(int ExitCode, string Stderr, bool OutputWritten)> RunAuditAsync(string corpusJson, params string[] extraArguments)
    {
        string corpus = _temp.WriteFile("corpus.json", corpusJson);
        string output = _temp.Combine("out", "audit.json");
        string generator = Path.Combine(AppContext.BaseDirectory, "Sy11a.Catalog.dll");

        (int exitCode, _, string stderr) = await _helper.RunAsync(
            "dotnet",
            [generator, "audit", "--corpus", corpus, "--no-fetch", "--output", output, .. extraArguments],
            TestContext.Current.CancellationToken);
        return (exitCode, stderr, File.Exists(output));
    }

    [Theory]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":1,"repositories":[{"name":"a","path":"/x","ref":"HEAD","projects":["A.csproj"]}]}""", "schemaVersion 1")]
    [InlineData(/*lang=json,strict*/ """{"repositories":[{"name":"a","path":"/x","ref":"HEAD","projects":["A.csproj"]}]}""", "schemaVersion 0")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":2,"repositories":null}""", "has no repositories")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":2,"repositories":[]}""", "has no repositories")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":2,"repositories":[{"name":"a","path":"/x","sha":"abc123","projects":["A.csproj"]}]}""", "corpus entry 'a' has \"sha\"")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":2,"repositories":[{"name":"a","path":"/x","sha":"abc123","ref":"HEAD","projects":["A.csproj"]}]}""", "corpus entry 'a' has \"sha\"")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":2,"repositories":[{"name":"a","path":"/x","projects":["A.csproj"]}]}""", "corpus entry 'a' has no \"ref\"")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":2,"repositories":[{"name":"a","path":"/x","ref":"HEAD","url":"https://h.example/r.git","projects":["A.csproj"]}]}""", "corpus entry 'a' names one of \"url\" and \"commit\" without the other")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":2,"repositories":[{"name":"a","path":"/x","ref":"HEAD","commit":"0123456789abcdef0123456789abcdef01234567","projects":["A.csproj"]}]}""", "corpus entry 'a' names one of \"url\" and \"commit\" without the other")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":2,"repositories":[{"name":"a","path":"/x","ref":"HEAD","url":"http://h.example/r.git","commit":"0123456789abcdef0123456789abcdef01234567","projects":["A.csproj"]}]}""", "corpus entry 'a' has \"url\" 'http://h.example/r.git'")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":2,"repositories":[{"name":"a","path":"/x","ref":"HEAD","url":"/srv/r.git","commit":"0123456789abcdef0123456789abcdef01234567","projects":["A.csproj"]}]}""", "corpus entry 'a' has \"url\" '/srv/r.git'")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":2,"repositories":[{"name":"a","path":"/x","ref":"HEAD","url":"file:///srv/r.git","commit":"0123456789abcdef0123456789abcdef01234567","projects":["A.csproj"]}]}""", "corpus entry 'a' has \"url\" 'file:///srv/r.git'")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":2,"repositories":[{"name":"a","path":"/x","ref":"HEAD","url":"ssh://h.example/r.git","commit":"0123456789abcdef0123456789abcdef01234567","projects":["A.csproj"]}]}""", "corpus entry 'a' has \"url\" 'ssh://h.example/r.git'")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":2,"repositories":[{"name":"a","path":"/x","ref":"HEAD","url":"git@h.example:r.git","commit":"0123456789abcdef0123456789abcdef01234567","projects":["A.csproj"]}]}""", "corpus entry 'a' has \"url\" 'git@h.example:r.git'")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":2,"repositories":[{"name":"a","path":"/x","ref":"HEAD","url":"https://user@h.example/r.git","commit":"0123456789abcdef0123456789abcdef01234567","projects":["A.csproj"]}]}""", "corpus entry 'a' has \"url\" 'https://user@h.example/r.git'")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":2,"repositories":[{"name":"a","path":"/x","ref":"HEAD","url":"https://h.example/r.git?x=1","commit":"0123456789abcdef0123456789abcdef01234567","projects":["A.csproj"]}]}""", "corpus entry 'a' has \"url\" 'https://h.example/r.git?x=1'")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":2,"repositories":[{"name":"a","path":"/x","ref":"HEAD","url":"https://h.example/r.git#f","commit":"0123456789abcdef0123456789abcdef01234567","projects":["A.csproj"]}]}""", "corpus entry 'a' has \"url\" 'https://h.example/r.git#f'")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":2,"repositories":[{"name":"a","path":"/x","ref":"HEAD","url":"https://h.example/r.git","commit":"0123456","projects":["A.csproj"]}]}""", "corpus entry 'a' has \"commit\" '0123456'")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":2,"repositories":[{"name":"a","path":"/x","ref":"HEAD","url":"https://h.example/r.git","commit":"0123456789ABCDEF0123456789ABCDEF01234567","projects":["A.csproj"]}]}""", "corpus entry 'a' has \"commit\" '0123456789ABCDEF0123456789ABCDEF01234567'")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":2,"repositories":[{"name":"a","path":"/x","ref":"HEAD","url":"https://h.example/r.git","commit":"origin/master","projects":["A.csproj"]}]}""", "corpus entry 'a' has \"commit\" 'origin/master'")]
    public async Task Invalid_corpus_exits_two_names_the_cause_and_writes_nothingAsync(string corpusJson, string expectedCause)
    {
        (int exitCode, string stderr, bool outputWritten) = await RunAuditAsync(corpusJson);

        Assert.Equal(2, exitCode);
        Assert.Contains(expectedCause, stderr, StringComparison.Ordinal);
        Assert.False(outputWritten);
    }

    [Fact]
    public async Task At_file_missing_a_selected_repository_exits_two_and_names_itAsync()
    {
        string at = _temp.WriteFile("at.json", /*lang=json,strict*/ """{"schemaVersion":1,"repositories":[{"name":"other","ref":"HEAD","sha":"0123456789abcdef0123456789abcdef01234567"}]}""");

        (int exitCode, string stderr, bool outputWritten) = await RunAuditAsync(
            /*lang=json,strict*/ """{"schemaVersion":2,"repositories":[{"name":"wanted","path":"/x","ref":"HEAD","projects":["A.csproj"]}]}""",
            "--at",
            at);

        Assert.Equal(2, exitCode);
        Assert.Contains("has no commit for: wanted", stderr, StringComparison.Ordinal);
        Assert.False(outputWritten);
    }

    [Fact]
    public async Task At_file_that_does_not_exist_exits_twoAsync()
    {
        (int exitCode, string stderr, bool outputWritten) = await RunAuditAsync(
            /*lang=json,strict*/ """{"schemaVersion":2,"repositories":[{"name":"a","path":"/x","ref":"HEAD","projects":["A.csproj"]}]}""",
            "--at",
            _temp.Combine("nope.json"));

        Assert.Equal(2, exitCode);
        Assert.Contains("--at file not found", stderr, StringComparison.Ordinal);
        Assert.False(outputWritten);
    }
}
