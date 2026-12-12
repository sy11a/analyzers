using System.Globalization;
using System.Text.Json.Nodes;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Sy11a.Arch.Catalog;

// R-020: a YAML scalar keeps its YAML type (`true`/`false` become
// bool, an integer a number, anything else a string), the same rule
// the editor's YAML language server uses before it validates against
// this schema.
internal static class CatalogYamlJson
{
    public static JsonNode? Parse(string yaml)
    {
        YamlStream stream = [];
        using StringReader reader = new(yaml);
        stream.Load(reader);
        if (stream.Documents.Count is 0 || stream.Documents[0].RootNode is null)
        {
            return null;
        }

        return Node(stream.Documents[0].RootNode);
    }

    private static JsonNode? Node(YamlNode node)
    {
        return node switch
        {
            YamlMappingNode map => Map(map),
            YamlSequenceNode sequence => Sequence(sequence),
            YamlScalarNode scalar => Scalar(scalar),
            _ => throw new InvalidOperationException("unsupported YAML node " + node.GetType().Name),
        };
    }

    private static JsonObject Map(YamlMappingNode map)
    {
        JsonObject result = [];
        foreach (KeyValuePair<YamlNode, YamlNode> pair in map.Children)
        {
            if (pair.Key is not YamlScalarNode scalarKey)
            {
                throw new YamlException("a mapping key must be a scalar");
            }

            string key = scalarKey.Value!;
            result[key] = Node(pair.Value);
        }

        return result;
    }

    private static JsonArray Sequence(YamlSequenceNode sequence)
    {
        JsonArray result = [];
        foreach (YamlNode child in sequence.Children)
        {
            result.Add(Node(child));
        }

        return result;
    }

    private static JsonNode? Scalar(YamlScalarNode scalar)
    {
        string text = scalar.Value ?? string.Empty;
        if (scalar.Style is not ScalarStyle.Plain)
        {
            return JsonValue.Create(text);
        }

        if (text is "true" or "True" or "TRUE" or "false" or "False" or "FALSE")
        {
            return JsonValue.Create(text is "true" or "True" or "TRUE");
        }

        if (text is "null" or "Null" or "NULL" or "~" or "")
        {
            return null;
        }

        if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long integer))
        {
            return JsonValue.Create(integer);
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
            ? JsonValue.Create(number)
            : JsonValue.Create(text);
    }
}
