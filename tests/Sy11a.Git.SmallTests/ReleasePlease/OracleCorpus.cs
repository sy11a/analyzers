using System.Text.Json.Nodes;

namespace Sy11a.Git.SmallTests.ReleasePlease;

/// <summary>
/// The oracle corpus of the release-please port (0010 R-041), read from the resources embedded in the test assembly.
/// </summary>
internal static class OracleCorpus
{
    private const string ResourcePrefix = "Sy11a.Git.Corpus.";

    public static IEnumerable<string> FileNames()
    {
        return typeof(OracleCorpus).Assembly
            .GetManifestResourceNames()
            .Where(static name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            .Select(static name => name[ResourcePrefix.Length..])
            .Order(StringComparer.Ordinal);
    }

    public static TheoryData<string> FileNameData()
    {
        TheoryData<string> data = [];
        foreach (string name in FileNames())
        {
            data.Add(name);
        }

        return data;
    }

    public static CorpusFile Read(string fileName)
    {
        using Stream stream = typeof(OracleCorpus).Assembly.GetManifestResourceStream(ResourcePrefix + fileName)
            ?? throw new InvalidOperationException("The corpus file " + fileName + " is not embedded.");
        using StreamReader reader = new(stream);

        string? first = reader.ReadLine();
        JsonNode header = JsonNode.Parse(first ?? throw new InvalidOperationException(fileName + " is empty."))!["header"]!;

        List<CorpusEntry> entries = [];
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length is 0)
            {
                continue;
            }

            JsonNode node = JsonNode.Parse(line)!;
            entries.Add(new CorpusEntry(
                node["id"]!.GetValue<string>(),
                node["message"]!.GetValue<string>(),
                node["prBody"]?.GetValue<string>(),
                node["expected"]!));
        }

        return new CorpusFile(fileName, header, entries);
    }
}
