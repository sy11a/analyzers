using Sy11a.Arch.Catalog;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// <c>CatalogLoader.Load</c> on inline YAML and the embedded schema (0005 R-020, R-021, R-050): a valid entry maps every field, an invalid one is a reported error that names the file and the JSON pointer, and nothing throws.
/// </summary>
public sealed class CatalogLoaderTests
{
    private const string Header =
        "kind: refactoring\n"
        + "source:\n"
        + "  name: A source\n"
        + "  url: https://example.com/a\n"
        + "text:\n"
        + "  why: Because.\n"
        + "  do: Do it.\n"
        + "  not: Not that.\n";

    private const string Operation = "operation:\n  - worker: do the thing\n";

    private const string ValidA = "id: a\n" + Header + Operation;

    private static readonly string _schema = ReadSchema();

    private static string ReadSchema()
    {
        using Stream stream = typeof(CatalogLoader).Assembly.GetManifestResourceStream("Sy11a.Arch.Catalog.schema.json")
            ?? throw new InvalidOperationException("the embedded schema is missing");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }

    private static string Valid(string id) => "id: " + id + "\n" + Header + Operation;

    private static CatalogLoadResult Load(params (string FileName, string Yaml)[] files) => CatalogLoader.Load(files, _schema);

    private static CatalogLoadResult LoadOne(string yaml) => Load(("a.yaml", yaml));

    // Every field of an entry on its own line, so that a mapping test is one comparison.
    private static string Describe(CatalogEntry entry)
    {
        string[] lines =
        [
            entry.Id + " " + entry.Kind + " " + entry.Template,
            entry.Source.Name + " <" + entry.Source.Url + ">",
            string.Join(" / ", entry.Text.Why, entry.Text.Do, entry.Text.Not),
            "smell " + string.Join(", ", entry.Smells),
            "applies " + string.Join(", ", entry.AppliesWhen),
            "avoid " + string.Join(", ", entry.AvoidWhen),
            "steps " + string.Join(", ", entry.Steps),
            "effects " + string.Join(", ", entry.EffectOnMetrics.Select(effect => effect.Metric + "=" + effect.Direction)),
            "verify " + string.Join(", ", entry.Verify),
            "conflicts " + string.Join(", ", entry.ConflictsWith),
            "requires " + string.Join(", ", entry.ManifestRequires),
        ];
        return string.Join('\n', lines);
    }

    private static void AssertSingleError(CatalogLoadResult result, string file, string text)
    {
        string error = Assert.Single(result.Errors);
        Assert.StartsWith(file + ": ", error, StringComparison.Ordinal);
        Assert.Contains(text, error, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_AValidEntryMapsEveryField()
    {
        const string yaml = "id: a\n"
            + "kind: pattern\n"
            + "source:\n  name: A source\n  url: https://example.com/a\n"
            + "text:\n  why: Because.\n  do: Do it.\n  not: Not that.\n"
            + "operation:\n  - mechanical: extract-method\n  - worker: name it\n"
            + "smell:\n  - rule: SYA0101\n  - advisory: type3-clone\n"
            + "verify: [build, tests]\n"
            + "template: sy11a-query\n";

        CatalogLoadResult result = LoadOne(yaml);

        Assert.Empty(result.Errors);
        Assert.Equal(
            "a Pattern sy11a-query\n"
            + "A source <https://example.com/a>\n"
            + "Because. / Do it. / Not that.\n"
            + "smell ByRule { Rule = SYA0101 }, ByAdvisory { Advisory = type3-clone }\n"
            + "applies \n"
            + "avoid \n"
            + "steps Mechanical { Provider = extract-method }, Worker { Intent = name it }\n"
            + "effects \n"
            + "verify build, tests\n"
            + "conflicts \n"
            + "requires ",
            Describe(Assert.Single(result.Entries)));
    }

    [Fact]
    public void Load_AnEntryUsingEveryOptionalFieldLoadsWithNoErrorAndMapsEveryField()
    {
        const string full = "id: full\n"
            + "kind: refactoring\n"
            + "source:\n  name: A source\n  url: https://example.com/a\n"
            + "text:\n  why: Because.\n  do: Do it.\n  not: Not that.\n"
            + "smell:\n  - rule: SYA0103\n  - advisory: structural-candidate\n"
            + "applies_when:\n  - metric_at_or_over: SYA0102\n  - public_api: false\n  - in_layer_with_shape: domain-core\n"
            + "avoid_when:\n  - public_api: true\n"
            + "operation:\n  - mechanical: move-type-to-file\n  - worker: split it\n"
            + "effect_on_metrics:\n  maintainability: up\n  cyclomatic: down\n  clones: same\n"
            + "verify: [build, tests, arch-check, no-new-clone]\n"
            + "conflicts_with: [other]\n"
            + "manifest_requires: [layers, modules]\n"
            + "template: sy11a-module\n";

        CatalogLoadResult result = Load(("full.yaml", full), ("other.yaml", Valid("other")));

        Assert.Empty(result.Errors);
        Assert.Equal(
            "full Refactoring sy11a-module\n"
            + "A source <https://example.com/a>\n"
            + "Because. / Do it. / Not that.\n"
            + "smell ByRule { Rule = SYA0103 }, ByAdvisory { Advisory = structural-candidate }\n"
            + "applies MetricAtOrOver { Rule = SYA0102 }, PublicApi { Value = False }, InLayerWithShape { Shape = domain-core }\n"
            + "avoid PublicApi { Value = True }\n"
            + "steps Mechanical { Provider = move-type-to-file }, Worker { Intent = split it }\n"
            + "effects clones=same, cyclomatic=down, maintainability=up\n"
            + "verify build, tests, arch-check, no-new-clone\n"
            + "conflicts other\n"
            + "requires layers, modules",
            Describe(result.Entries.Single(e => e.Id is "full")));
    }

    [Fact]
    public void Load_ZeroFilesGiveZeroEntriesAndNoErrors()
    {
        CatalogLoadResult result = Load();

        Assert.Empty(result.Entries);
        Assert.Empty(result.Errors);
    }

    // The pointer is the one of the offending value; every row also leaves the entry unloaded.
    // The first four rows are items with two keys, which the schema's `oneOf` of single-key objects rejects.
    [Theory]
    [InlineData(ValidA + "smell:\n  - { rule: SYA0101, advisory: type3-clone }\n", "/smell/0", "oneOf: Expected 1 matching")]
    [InlineData(ValidA + "applies_when:\n  - { public_api: true, metric_at_or_over: SYA0101 }\n", "/applies_when/0", "oneOf: Expected 1 matching")]
    [InlineData(ValidA + "avoid_when:\n  - { public_api: true, in_layer_with_shape: domain-core }\n", "/avoid_when/0", "oneOf: Expected 1 matching")]
    [InlineData("id: a\n" + Header + "operation:\n  - { mechanical: rename, worker: also this }\n", "/operation/0", "oneOf: Expected 1 matching")]
    [InlineData(ValidA + "bogus: 1\n", "/bogus", "All values fail against the false schema")]
    [InlineData(ValidA + "applies_when: [{ owner: x }]\n", "/applies_when/0", "additionalProperties: ")]
    [InlineData(ValidA + "smell:\n  - rule: CA1502\n", "/smell/0/rule", "pattern: ")]
    [InlineData(ValidA + "template: sy11a-saga\n", "/template", "enum: ")]
    [InlineData("id: a\n" + Header + "operation:\n  - mechanical: extract-interface\n", "/operation/0/mechanical", "enum: ")]
    [InlineData("id: a\nkind: refactoring\nsource:\n  name: A source\n  url: https://example.com/a\ntext:\n  why: Because.\n  do: Do it.\n" + Operation, "/text", "required: Required properties [\"not\"")]
    public void Load_AnInvalidEntryIsAnErrorNamingTheFileAndThePointer(string yaml, string jsonPath, string message)
    {
        CatalogLoadResult result = LoadOne(yaml);

        Assert.Empty(result.Entries);
        Assert.Contains(result.Errors, error => error.StartsWith("a.yaml: " + jsonPath + ": ", StringComparison.Ordinal) && error.Contains(message, StringComparison.Ordinal));
    }

    // One key per smell, condition and step item is the schema's rule (a `oneOf` of single-key objects).
    [Fact]
    public void Load_AnItemWithExactlyOneKeyPerSmellConditionAndStepLoads()
    {
        const string yaml = ValidA
            + "smell:\n  - rule: SYA0101\n  - advisory: type3-clone\n"
            + "applies_when:\n  - metric_at_or_over: SYA0101\n  - public_api: true\n  - in_layer_with_shape: domain-core\n"
            + "avoid_when:\n  - public_api: false\n";

        CatalogLoadResult result = LoadOne(yaml);

        string outcome = "errors [" + string.Join(';', result.Errors) + "] entries [" + string.Join(',', result.Entries.Select(e => e.Id)) + "]";
        Assert.Equal("errors [] entries [a]", outcome);
    }

    [Fact]
    public void Load_AnIdThatDiffersFromTheFileNameIsAnError()
    {
        CatalogLoadResult result = Load(("b.yaml", ValidA));

        Assert.Empty(result.Entries);
        AssertSingleError(result, "b.yaml", "'a'");
    }

    [Fact]
    public void Load_ADuplicateIdIsAnError()
    {
        CatalogLoadResult result = Load(("a.yaml", ValidA), ("a.yaml", ValidA));

        _ = Assert.Single(result.Entries);
        AssertSingleError(result, "a.yaml", "duplicate id 'a'");
    }

    [Fact]
    public void Load_ConflictsWithNamingAnUnknownEntryIsAnError()
    {
        CatalogLoadResult result = LoadOne(ValidA + "conflicts_with: [ghost]\n");

        AssertSingleError(result, "a.yaml", "'ghost'");
    }

    [Fact]
    public void Load_SortsTheErrorsAndTwoRunsGiveEqualResults()
    {
        (string, string)[] files =
        [
            ("z.yaml", Valid("z") + "bogus: 1\n"),
            ("b.yaml", Valid("a")),
            ("m.yaml", Valid("m") + "template: nope\n"),
            ("a.yaml", ValidA + "conflicts_with: [ghost]\n"),
        ];

        CatalogLoadResult first = Load(files);
        CatalogLoadResult second = Load(files);

        Assert.True(first.Errors.Count >= 4, string.Join('\n', first.Errors));
        Assert.Equal<string>([.. first.Errors.Order(StringComparer.Ordinal)], first.Errors, StringComparer.Ordinal);
        Assert.Equal<string>(first.Errors, second.Errors, StringComparer.Ordinal);
        Assert.Equal<string>([.. first.Entries.Select(e => e.Id)], [.. second.Entries.Select(e => e.Id)], StringComparer.Ordinal);
    }

    [Fact]
    public void Load_SortsTheEntriesById()
    {
        CatalogLoadResult result = Load(("z.yaml", Valid("z")), ("a.yaml", ValidA), ("m.yaml", Valid("m")));

        Assert.Empty(result.Errors);
        Assert.Equal<string>(["a", "m", "z"], [.. result.Entries.Select(e => e.Id)], StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("id: [a\n")]
    [InlineData("- id: a\n- id: b\n")]
    [InlineData("")]
    [InlineData("just a scalar\n")]
    [InlineData(ValidA + "applies_when: [{ owner: x }]\n")]
    [InlineData(ValidA + "effect_on_metrics: { cyclomatic: sideways }\n")]
    [InlineData(ValidA + "smell: [{ rule: CA1502 }]\n")]
    [InlineData(ValidA + "avoid_when: [{ public_api: maybe }]\n")]
    [InlineData(ValidA + "verify: [lint]\n")]
    public void Load_NeverThrowsAndReportsAnErrorForMalformedYamlOrAnInvalidValue(string yaml)
    {
        CatalogLoadResult? result = null;

        Exception? exception = Record.Exception(() => result = LoadOne(yaml));

        Assert.Null(exception);
        Assert.NotNull(result);
        Assert.Empty(result.Entries);
        Assert.NotEmpty(result.Errors);
        Assert.All(result.Errors, error => Assert.StartsWith("a.yaml: ", error, StringComparison.Ordinal));
    }

    [Fact]
    public void Load_ARuleIdMatchingThePatternButNotInTheRuleSetIsAcceptedBecauseTheLoaderDoesNotKnowTheRuleSet()
    {
        CatalogLoadResult result = LoadOne(ValidA + "smell:\n  - rule: SYA0199\n");

        Assert.Empty(result.Errors);
        Assert.Equal<CatalogSmell>([new CatalogSmell.ByRule("SYA0199")], Assert.Single(result.Entries).Smells);
    }
}
