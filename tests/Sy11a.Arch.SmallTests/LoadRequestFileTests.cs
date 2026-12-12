using System.Text.Json;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The load request file (#1369 S2b, <see cref="LoadRequestFile"/>): the parent writes it into a new file of its run directory,
/// and the child reads it back before anything of the repository runs. What the child reads is what the parent wrote; a request
/// that is missing, a link, past the 4 MiB bound, JSON null, of another schema, without a target, without a required field or
/// not JSON stops the child with no result.
/// </summary>
public sealed class LoadRequestFileTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string RequestPath => _temp.Combine("load-request.json");

    [Fact]
    public void AWrittenRequest_ReadsBackAsWritten()
    {
        Dictionary<string, string> properties = new(StringComparer.Ordinal) { ["Configuration"] = "Release" };
        LoadRequest written = new(
            LoadRequest.CurrentSchema,
            properties,
            [new LoadRequestTarget("/repo/A.slnx", "/run/load-result-0.json", "AA"), new LoadRequestTarget("/repo/B/B.csproj", "/run/load-result-1.json", "BB")]);

        LoadRequestFile.Write(written, RequestPath);
        LoadRequest read = LoadRequestFile.Read(RequestPath);

        Assert.Equal(LoadRequest.CurrentSchema, read.Schema);
        Assert.Equal(properties, read.GlobalProperties);
        Assert.Equal(written.Targets, read.Targets);
    }

    [Fact]
    public void ARequestWithNoGlobalProperties_ReadsBackWithNone()
    {
        LoadRequestFile.Write(new LoadRequest(LoadRequest.CurrentSchema, GlobalProperties: null, [new LoadRequestTarget("/repo/A.slnx", "/run/r.json", "AA")]), RequestPath);

        Assert.Null(LoadRequestFile.Read(RequestPath).GlobalProperties);
    }

    // The parent writes into a new file only: a file already at the path is never overwritten.
    [Fact]
    public void Write_RefusesAFileAlreadyThere()
    {
        File.WriteAllText(RequestPath, "planted");

        _ = Assert.Throws<IOException>(() => LoadRequestFile.Write(new LoadRequest(LoadRequest.CurrentSchema, GlobalProperties: null, [new LoadRequestTarget("/a", "/b", "C")]), RequestPath));

        Assert.Equal("planted", File.ReadAllText(RequestPath));
    }

    [Fact]
    public void AMissingRequest_IsRefused()
        => AssertBoundRefusal(RequestPath);

    [Fact]
    public void ARequestThatIsALink_IsRefused()
    {
        string real = _temp.Combine("real.json");
        LoadRequestFile.Write(new LoadRequest(LoadRequest.CurrentSchema, GlobalProperties: null, [new LoadRequestTarget("/a", "/b", "C")]), real);
        _ = File.CreateSymbolicLink(RequestPath, real);

        AssertBoundRefusal(RequestPath);
    }

    // One byte past the 4 MiB bound is refused before the file is read; a request of exactly the bound is read.
    [Fact]
    public void ARequestPastTheBound_IsRefused_AndOneAtTheBoundIsRead()
    {
        const int bound = 4 * 1024 * 1024;
        const string json = "{\"schema\":1,\"globalProperties\":null,\"targets\":[{\"entryFile\":\"/a\",\"resultFile\":\"/b\",\"nonce\":\"C\"}]}";
        File.WriteAllText(RequestPath, json + new string(' ', bound - json.Length));
        Assert.Equal("/a", Assert.Single(LoadRequestFile.Read(RequestPath).Targets).EntryFile);

        File.AppendAllText(RequestPath, " ");

        AssertBoundRefusal(RequestPath);
    }

    [Fact]
    public void ARequestOfJsonNull_IsRefused()
    {
        File.WriteAllText(RequestPath, "null");

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => LoadRequestFile.Read(RequestPath));

        Assert.Equal($"the load request {RequestPath} holds JSON null (#1369)", refused.Message);
    }

    [Theory]
    [InlineData("{\"schema\":2,\"globalProperties\":null,\"targets\":[{\"entryFile\":\"/a\",\"resultFile\":\"/b\",\"nonce\":\"C\"}]}")]
    [InlineData("{\"schema\":1,\"globalProperties\":null,\"targets\":[]}")]
    public void ARequestOfAnotherSchemaOrWithNoTarget_IsRefused(string json)
    {
        File.WriteAllText(RequestPath, json);

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => LoadRequestFile.Read(RequestPath));

        Assert.Equal($"the load request {RequestPath} is not a schema v1 request with at least one target (#1369)", refused.Message);
    }

    // The contract is strict: a missing required field, an unknown member, a duplicate property and text that is not JSON all
    // fail the read.
    [Theory]
    [InlineData("{\"schema\":1}")]
    [InlineData("{\"schema\":1,\"globalProperties\":null,\"targets\":[{\"entryFile\":\"/a\",\"nonce\":\"C\"}]}")]
    [InlineData("{\"schema\":1,\"globalProperties\":null,\"targets\":[{\"entryFile\":\"/a\",\"resultFile\":\"/b\",\"nonce\":\"C\"}],\"extra\":1}")]
    [InlineData("{\"schema\":1,\"schema\":1,\"globalProperties\":null,\"targets\":[{\"entryFile\":\"/a\",\"resultFile\":\"/b\",\"nonce\":\"C\"}]}")]
    [InlineData("not json")]
    public void ARequestOutsideTheContract_IsRefused(string json)
    {
        File.WriteAllText(RequestPath, json);

        _ = Assert.ThrowsAny<JsonException>(() => LoadRequestFile.Read(RequestPath));
    }

    private static void AssertBoundRefusal(string path)
    {
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => LoadRequestFile.Read(path));

        Assert.Equal($"the load request {path} is missing, a link or larger than 4194304 bytes (#1369)", refused.Message);
    }
}
