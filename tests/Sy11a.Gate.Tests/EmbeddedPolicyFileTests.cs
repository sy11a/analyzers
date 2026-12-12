using System.Text.Json;

namespace Sy11a.Gate.Tests;

public sealed class EmbeddedPolicyFileTests
{
    [Fact]
    public void A_read_step_JsonException_surfaces_unwrapped()
    {
        JsonException thrown = new("read step failure");

        JsonException caught = Assert.Throws<JsonException>(() => EmbeddedPolicyFile.Parse<int>(
            "{}",
            "policy.json",
            JsonValueKind.Object,
            "root must be an object",
            _ => throw thrown));

        Assert.Same(thrown, caught);
    }

    [Fact]
    public void Text_that_is_not_JSON_is_wrapped_as_invalid_data()
    {
        InvalidDataException caught = Assert.Throws<InvalidDataException>(() => EmbeddedPolicyFile.Parse<int>(
            "{ not json",
            "policy.json",
            JsonValueKind.Object,
            "root must be an object",
            _ => 0));

        Assert.Contains("policy.json is not valid JSON", caught.Message, StringComparison.Ordinal);
        _ = Assert.IsType<JsonException>(caught.InnerException, exactMatch: false);
    }
}
