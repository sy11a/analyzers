using System.Text.Json.Serialization;

namespace Sy11a.Catalog.Model;

internal sealed record RuleEntry(
    string Id,
    string Package,
    string Title,
    string Category,
    string Description,
    string? HelpUri,
    string DefaultSeverity,
    bool EnabledByDefault,
    bool HasCodeFix,
    bool FixAll,
    Decision Decision,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RuleText? Text = null);