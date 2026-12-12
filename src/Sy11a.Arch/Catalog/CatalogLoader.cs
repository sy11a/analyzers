using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Pointer;
using Json.Schema;

namespace Sy11a.Arch.Catalog;

// R-020, R-021, R-050 (case 0005) and plan Q1: reads the embedded
// entries plus the embedded `schema.json`, validates each, and maps
// to a typed `CatalogEntry`. The schema is the only validator.
internal static class CatalogLoader
{
    private const string SchemaResourceName = "Sy11a.Arch.Catalog.schema.json";
    private const string EntryResourcePrefix = "Sy11a.Arch.Catalog.patterns.";
    private const string YamlExtension = ".yaml";
    private static readonly EvaluationOptions _evaluationOptions = new() { OutputFormat = OutputFormat.List };

    public static CatalogLoadResult LoadEmbedded()
    {
        Assembly assembly = typeof(CatalogLoader).Assembly;
        List<(string FileName, string Yaml)> files = [];
        foreach (string name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(EntryResourcePrefix, StringComparison.Ordinal))
            {
                continue;
            }

            string suffix = name[EntryResourcePrefix.Length..];
            if (!suffix.EndsWith(YamlExtension, StringComparison.Ordinal))
            {
                continue;
            }

            using Stream stream = assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException("embedded resource '" + name + "' not found");
            using StreamReader reader = new(stream);
            files.Add((suffix, reader.ReadToEnd()));
        }

        using Stream schemaStream = assembly.GetManifestResourceStream(SchemaResourceName)
            ?? throw new InvalidOperationException("embedded resource '" + SchemaResourceName + "' not found");
        using StreamReader schemaReader = new(schemaStream);
        return Load(files, schemaReader.ReadToEnd());
    }

    public static CatalogLoadResult Load(IReadOnlyList<(string FileName, string Yaml)> files, string schemaJson)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(schemaJson);

        JsonSchema schema = JsonSchema.FromText(schemaJson);
        List<CatalogEntry> entries = [];
        HashSet<string> seenIds = [with(StringComparer.Ordinal)];
        List<string> errors = [];

        foreach ((string fileName, string yaml) in files)
        {
            ParseAndMap(fileName, yaml, schema, entries, seenIds, errors);
        }

        ValidateConflictsWith(entries, errors);

        return new CatalogLoadResult(
            entries.OrderBy(entry => entry.Id, StringComparer.Ordinal).ToList(),
            errors.Order(StringComparer.Ordinal).ToList());
    }

    private static void ParseAndMap(string fileName, string yaml, JsonSchema schema, List<CatalogEntry> entries, HashSet<string> seenIds, List<string> errors)
    {
        JsonNode? root;
        try
        {
            root = CatalogYamlJson.Parse(yaml);
        }
        catch (YamlDotNet.Core.YamlException ex)
        {
            errors.Add(fileName + ": not valid YAML: " + ex.Message);
            return;
        }

        if (root is null)
        {
            errors.Add(fileName + ": empty catalog entry");
            return;
        }

        if (root is not JsonObject obj)
        {
            errors.Add(fileName + ": the catalog entry must be a mapping");
            return;
        }

        JsonElement element = JsonSerializer.SerializeToElement(obj);
        EvaluationResults result = schema.Evaluate(element, _evaluationOptions);
        if (!result.IsValid)
        {
            CollectSchemaErrors(result, errors, fileName);
            return;
        }

        CatalogEntry entry = MapEntry(obj);
        string expectedId = Path.GetFileNameWithoutExtension(fileName);
        if (!string.Equals(entry.Id, expectedId, StringComparison.Ordinal))
        {
            errors.Add(fileName + ": id '" + entry.Id + "' does not match the file name '" + expectedId + "'");
            return;
        }

        if (!seenIds.Add(entry.Id))
        {
            errors.Add(fileName + ": duplicate id '" + entry.Id + "'");
            return;
        }

        entries.Add(entry);
    }

    private static void CollectSchemaErrors(EvaluationResults result, List<string> errors, string fileName)
    {
        if (result.IsValid || result.Details is null)
        {
            return;
        }

        int addedBefore = errors.Count;
        foreach (EvaluationResults detail in result.Details)
        {
            if (detail.IsValid)
            {
                continue;
            }

            Dictionary<string, string>? detailErrors = detail.Errors;
            if (detailErrors is null || detailErrors.Count is 0)
            {
                continue;
            }

            string? message = TryFormatErrors(detailErrors);
            if (message is null)
            {
                continue;
            }

            JsonPointer? pointer = detail.InstanceLocation;
            string location = pointer?.ToString() ?? string.Empty;
            errors.Add(fileName + ": " + location + ": " + message);
        }

        if (errors.Count == addedBefore)
        {
            JsonPointer? pointer = result.InstanceLocation;
            string location = pointer?.ToString() ?? string.Empty;
            errors.Add(fileName + ": " + location + ": validation failed");
        }
    }

    private static string? TryFormatErrors(Dictionary<string, string> errors)
    {
        return errors.Count is 0
            ? null
            : string.Join("; ", errors.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + ": " + p.Value));
    }

    private static void ValidateConflictsWith(List<CatalogEntry> entries, List<string> errors)
    {
        if (entries.Count is 0)
        {
            return;
        }

        HashSet<string> ids = new(entries.Select(entry => entry.Id), StringComparer.Ordinal);
        foreach (CatalogEntry entry in entries)
        {
            foreach (string conflict in entry.ConflictsWith)
            {
                if (!ids.Contains(conflict))
                {
                    errors.Add(entry.Id + YamlExtension + ": conflicts_with names an entry that is not loaded: '" + conflict + "'");
                }
            }
        }
    }

    // R-020, R-021: direct reads after the schema pass; `!` is safe because `required` + `additionalProperties: false` keep every required key present.
    private static CatalogEntry MapEntry(JsonObject obj)
    {
        JsonObject sourceObj = obj["source"]!.AsObject();
        JsonObject textObj = obj["text"]!.AsObject();
        return new CatalogEntry(
            Id: obj["id"]!.GetValue<string>(),
            Kind: MapKind(obj["kind"]!.GetValue<string>()),
            Source: new CatalogSource(sourceObj["name"]!.GetValue<string>(), sourceObj["url"]!.GetValue<string>()),
            Text: new CatalogText(textObj["why"]!.GetValue<string>(), textObj["do"]!.GetValue<string>(), textObj["not"]!.GetValue<string>()),
            Smells: MapArray(obj, "smell", entry => MapOneSmell(entry)),
            AppliesWhen: MapArray(obj, "applies_when", entry => MapOneCondition(entry)),
            AvoidWhen: MapArray(obj, "avoid_when", entry => MapOneCondition(entry)),
            Steps: MapArray(obj, "operation", entry => MapOneStep(entry)),
            EffectOnMetrics: MapEffects(obj),
            Verify: MapStringList(obj, "verify"),
            ConflictsWith: MapStringList(obj, "conflicts_with"),
            ManifestRequires: MapStringList(obj, "manifest_requires"),
            Template: obj["template"]?.GetValue<string>());
    }

    private static CatalogKind MapKind(string kind)
    {
        return kind switch
        {
            "pattern" => CatalogKind.Pattern,
            "refactoring" => CatalogKind.Refactoring,
            _ => throw new UnreachableException(),
        };
    }

    // Plan Q2: closed vocabulary; `oneOf` + `additionalProperties: false` guarantee exactly one listed key.
    private static CatalogSmell MapOneSmell(JsonObject entry)
    {
        return entry.ContainsKey("rule")
            ? new CatalogSmell.ByRule(entry["rule"]!.GetValue<string>())
            : new CatalogSmell.ByAdvisory(entry["advisory"]!.GetValue<string>());
    }

    private static CatalogCondition MapOneCondition(JsonObject entry)
    {
        if (entry.ContainsKey("public_api"))
        {
            return new CatalogCondition.PublicApi(entry["public_api"]!.GetValue<bool>());
        }

        if (entry.ContainsKey("in_layer_with_shape"))
        {
            return new CatalogCondition.InLayerWithShape(entry["in_layer_with_shape"]!.GetValue<string>());
        }

        return new CatalogCondition.MetricAtOrOver(entry["metric_at_or_over"]!.GetValue<string>());
    }

    private static CatalogStep MapOneStep(JsonObject entry)
    {
        if (entry.TryGetPropertyValue("mechanical", out JsonNode? node))
        {
            return new CatalogStep.Mechanical(node!.GetValue<string>());
        }

        return new CatalogStep.Worker(entry["worker"]!.GetValue<string>());
    }

    private static IReadOnlyList<T> MapArray<T>(JsonObject obj, string key, Func<JsonObject, T> map)
    {
        if (obj[key] is not JsonArray array)
        {
            return [];
        }

        List<T> result = [];
        foreach (JsonNode? item in array)
        {
            result.Add(map(item!.AsObject()));
        }

        return result;
    }

    // R-021: ordinal by metric keeps a serialised entry byte-stable.
    private static IReadOnlyList<CatalogMetricEffect> MapEffects(JsonObject obj)
    {
        if (obj["effect_on_metrics"] is not JsonObject metrics)
        {
            return [];
        }

        SortedDictionary<string, string> sorted = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, JsonNode?> pair in metrics)
        {
            sorted.Add(pair.Key, pair.Value!.GetValue<string>());
        }

        return sorted.Select(kvp => new CatalogMetricEffect(kvp.Key, kvp.Value)).ToList();
    }

    private static IReadOnlyList<string> MapStringList(JsonObject obj, string key)
    {
        if (obj[key] is not JsonArray array)
        {
            return [];
        }

        return array.Select(item => item!.GetValue<string>()).ToList();
    }
}
