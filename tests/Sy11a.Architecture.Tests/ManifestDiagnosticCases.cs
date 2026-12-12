using static Sy11a.Architecture.Tests.ManifestHarness;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// One row per check of the manifest validation: the YAML, then each expected problem as <c>line|message fragment</c>
/// (the line is 0-based, the index in the <see cref="ManifestHarness.Lines"/> call).
/// </summary>
internal static class ManifestDiagnosticCases
{
    private const string Version = "version: 1";

    public static IEnumerable<TheoryDataRow<string, string>> All()
    {
        return UnknownKeys()
            .Concat(WrongTypes())
            .Concat(ScalarsAndEntries())
            .Concat(RequiredKeysAndVersion())
            .Concat(NamesAndPatterns())
            .Concat(GlobalPatterns())
            .Concat(DenyAllowAndShapes())
            .Concat(RuleReferences())
            .Concat(DebtAndMetrics())
            .Concat(MetricDebtKeys())
            .Concat(ShapeDebt())
            .Concat(ShapeDebtValues())
            .Concat(NullsAndEmpties());
    }

    private static IEnumerable<TheoryDataRow<string, string>> NullsAndEmpties()
    {
        string[] rule = ["rules:", "  - from: '*'", "    to: ['N:A']", "    principle: p", "    debt: true"];

        yield return Row(
            "a null reason with debt true",
            Lines([Version, .. rule, "    reason:"]),
            "6|the rule 'reason' value must be a string");
        yield return Row(
            "an empty reason with debt true",
            Lines([Version, .. rule, "    reason: \"\""]),
            "6|the rule 'reason' value must be a non-empty string");
        yield return Row(
            "an empty reason without debt",
            Lines([Version, .. rule[..^1], "    reason: \"\""]),
            "5|the rule 'reason' value must be a non-empty string");
        yield return Row(
            "a null style",
            Lines(Version, "style: null", "rules: []"),
            "1|the 'style' value must be a string");
        yield return Row(
            "a null metric_debt project",
            Lines(Version, "rules: []", "metric_debt:", "  - project: ~", "    symbol: 'T:A'", "    class_coupling: 1"),
            "3|the metric_debt 'project' value must be a string");
        yield return Row(
            "an empty metric_debt project",
            Lines(Version, "rules: []", "metric_debt:", "  - project: \"\"", "    symbol: 'T:A'", "    class_coupling: 1"),
            "3|the metric_debt 'project' value must be a non-empty string");
    }

    private static TheoryDataRow<string, string> Row(string name, string yaml, params string[] expected)
        => new(yaml, string.Join('\n', expected)) { TestDisplayName = name };

    private static IEnumerable<TheoryDataRow<string, string>> UnknownKeys()
    {
        yield return Row(
            "unknown root key",
            Lines(Version, "rules: []", "bogus: 1"),
            "2|unknown key 'bogus'");
        yield return Row(
            "unknown layer key",
            Lines(Version, "layers:", "  Domain:", "    namespaces: [A]", "    colour: red", "rules: []"),
            "4|unknown key 'colour'");
        yield return Row(
            "unknown set key",
            Lines(Version, "sets:", "  s:", "    allow: ['N:A']", "    extra: 1", "rules: []"),
            "4|unknown key 'extra'");
        yield return Row(
            "unknown rule key",
            Lines(Version, "rules:", "  - from: '*'", "    to: ['N:A']", "    principle: p", "    zzz: 1"),
            "5|unknown key 'zzz'");
        yield return Row(
            "unknown metric_debt key",
            Lines(Version, "rules: []", "metric_debt:", "  - project: P", "    symbol: 'T:A.B'", "    cyclomatic_complexity: 1", "    zzz: 1"),
            "6|unknown key 'zzz'");
    }

    private static IEnumerable<TheoryDataRow<string, string>> WrongTypes()
    {
        yield return Row(
            "modules is not a mapping",
            Lines(Version, "modules: [a]", "rules: []"),
            "1|the 'modules' value must be a mapping");
        yield return Row(
            "layers is not a mapping",
            Lines(Version, "layers: 5", "rules: []"),
            "1|the 'layers' value must be a mapping");
        yield return Row(
            "sets is not a mapping",
            Lines(Version, "sets: [a]", "rules: []"),
            "1|the 'sets' value must be a mapping");
        yield return Row(
            "rules is not a list",
            Lines(Version, "rules: 5"),
            "1|the 'rules' value must be a list");
        yield return Row(
            "metric_debt is not a list",
            Lines(Version, "rules: []", "metric_debt: 5"),
            "2|the 'metric_debt' value must be a list");
        yield return Row(
            "a layer entry is not a mapping",
            Lines(Version, "layers:", "  Domain: [A]", "rules: []"),
            "2|the layer 'Domain' entry must be a mapping");
        yield return Row(
            "a set entry is not a mapping",
            Lines(Version, "sets:", "  s: [A]", "rules: []"),
            "2|the set 's' entry must be a mapping");
        yield return Row(
            "a module's patterns are not a list",
            Lines(Version, "modules:", "  M: A", "rules: []"),
            "2|the namespace patterns of module 'M' must be a list");
        yield return Row(
            "a rule is not a mapping",
            Lines(Version, "rules:", "  - just text"),
            "2|the rule #0 must be a mapping");
        yield return Row(
            "a metric_debt entry is not a mapping",
            Lines(Version, "rules: []", "metric_debt:", "  - just text"),
            "3|the metric_debt entry #0 must be a mapping");
        yield return Row(
            "style is not a string",
            Lines(Version, "style: [a]", "rules: []"),
            "1|the 'style' value must be a string");
    }

    private static IEnumerable<TheoryDataRow<string, string>> ScalarsAndEntries()
    {
        yield return Row(
            "an empty to entry",
            Lines(Version, "rules:", "  - from: '*'", "    to: ['']", "    principle: p"),
            "3|the rule 'to' entries must be non-empty strings");
        yield return Row(
            "a bare to entry",
            Lines(Version, "rules:", "  - from: '*'", "    to:", "      - ", "    principle: p"),
            "4|the rule 'to' entries must be strings");
        yield return Row(
            "a quoted version",
            Lines("version: \"1\"", "rules: []"),
            "0|the 'version' value must be an integer");
        yield return Row(
            "a signed version",
            Lines("version: +1", "rules: []"),
            "0|the 'version' value must be an integer");
        yield return Row(
            "a quoted debt",
            Lines(Version, "rules:", "  - from: '*'", "    to: ['N:A']", "    principle: p", "    debt: \"true\"", "    reason: r"),
            "5|the 'debt' value must be a boolean");
        yield return Row(
            "a quoted metric",
            Lines(Version, "rules: []", "metric_debt:", "  - project: P", "    symbol: 'T:A'", "    class_coupling: \"5\""),
            "5|the 'class_coupling' value must be a non-negative integer");
        yield return Row(
            "a metric with a bad value is the only report",
            Lines(Version, "rules: []", "metric_debt:", "  - project: P", "    symbol: 'T:A'", "    class_coupling: many"),
            "5|the 'class_coupling' value must be a non-negative integer");
        yield return Row(
            "a non-ASCII identifier in a pattern",
            Lines(Version, "modules:", "  M: ['Acme.Dömain']", "rules: []"),
            "2|invalid namespace pattern 'Acme.Dömain'");
        yield return Row(
            "a layer whose only namespace is invalid",
            Lines(Version, "layers:", "  L:", "    namespaces: ['A..B']", "rules: []"),
            "3|invalid namespace pattern 'A..B'");
        yield return Row(
            "a layer with an empty namespaces list",
            Lines(Version, "layers:", "  L:", "    deny: ['T:X']", "    namespaces: []", "rules: []"),
            "4|the layer 'L' must list at least one namespace pattern");
        yield return Row(
            "two YAML documents",
            Lines(Version, "rules: []", "---", Version, "rules: []"),
            "2|the manifest must be a single YAML document");
        yield return Row(
            "to is not a list",
            Lines(Version, "rules:", "  - from: '*'", "    to: 'N:A'", "    principle: p"),
            "3|the rule 'to' value must be a list");
    }

    private static IEnumerable<TheoryDataRow<string, string>> RequiredKeysAndVersion()
    {
        yield return Row("version is not an integer", Lines("version: one", "rules: []"), "0|the 'version' value must be an integer");
        yield return Row("version is not 1", Lines("version: 2", "rules: []"), "0|the 'version' value must be 1");
        yield return Row("missing version", Lines("rules: []"), "0|missing required key 'version'");
        yield return Row("missing rules", Lines(Version), "0|missing required key 'rules'");
        yield return Row(
            "missing from",
            Lines(Version, "rules:", "  - to: ['N:A']", "    principle: p"),
            "2|missing required key 'from'");
        yield return Row(
            "missing to",
            Lines(Version, "rules:", "  - from: '*'", "    principle: p"),
            "2|missing required key 'to'");
        yield return Row(
            "missing principle",
            Lines(Version, "rules:", "  - from: '*'", "    to: ['N:A']"),
            "2|missing required key 'principle'");
        yield return Row(
            "missing layer namespaces",
            Lines(Version, "layers:", "  Domain:", "    deny: ['T:X']", "rules: []"),
            "3|missing required key 'namespaces'");
        yield return Row(
            "missing metric_debt project",
            Lines(Version, "rules: []", "metric_debt:", "  - symbol: 'T:A'", "    class_coupling: 1"),
            "3|missing required key 'project'");
        yield return Row(
            "missing metric_debt symbol",
            Lines(Version, "rules: []", "metric_debt:", "  - project: P", "    class_coupling: 1"),
            "3|missing required key 'symbol'");
    }

    private static IEnumerable<TheoryDataRow<string, string>> NamesAndPatterns()
    {
        yield return Row(
            "a module needs at least one pattern",
            Lines(Version, "modules:", "  M: []", "rules: []"),
            "2|the module 'M' must list at least one namespace pattern");
        yield return Row(
            "invalid module name",
            Lines(Version, "modules:", "  1bad: [A]", "rules: []"),
            "2|invalid name '1bad'");
        yield return Row(
            "a name never starts with @",
            Lines(Version, "layers:", "  '@x':", "    namespaces: [A]", "rules: []"),
            "2|invalid name '@x'");
        yield return Row(
            "invalid set name",
            Lines(Version, "sets:", "  'a b':", "    allow: ['N:A']", "rules: []"),
            "2|invalid name 'a b'");
        yield return Row(
            "a name cannot be both a layer and a set",
            Lines(Version, "layers:", "  Core:", "    namespaces: [A]", "sets:", "  Core:", "    allow: ['N:B']", "rules: []"),
            "5|duplicate name 'Core'");
        yield return Row(
            "a name cannot be both a module and a layer",
            Lines(Version, "modules:", "  Core: [A]", "layers:", "  Core:", "    namespaces: [B]", "rules: []"),
            "4|duplicate name 'Core'");
        yield return Row(
            "double star in a module pattern",
            Lines(Version, "modules:", "  M: ['A', 'A.**']", "rules: []"),
            "2|invalid namespace pattern 'A.**'");
        yield return Row(
            "partial segment wildcard in a layer pattern",
            Lines(Version, "layers:", "  L:", "    namespaces: ['A', 'Acme*']", "rules: []"),
            "3|invalid namespace pattern 'Acme*'");
        yield return Row(
            "empty segment in a layer pattern",
            Lines(Version, "layers:", "  L:", "    namespaces: ['A', 'A..B']", "rules: []"),
            "3|invalid namespace pattern 'A..B'");
        yield return Row(
            "invalid namespace pattern as a rule target",
            Lines(Version, "rules:", "  - from: '*'", "    to: ['N:A.**']", "    principle: p"),
            "3|invalid namespace pattern 'A.**'");
    }

    private static IEnumerable<TheoryDataRow<string, string>> GlobalPatterns()
    {
        yield return Row(
            "<global> as a rule target",
            Lines(Version, "rules:", "  - from: '*'", "    to: ['N:<global>']", "    principle: p"),
            "3|invalid namespace pattern '<global>'");
        yield return Row(
            "<global> as a layer deny entry",
            Lines(Version, "layers:", "  L:", "    namespaces: [A]", "    deny: ['N:<global>']", "rules: []"),
            "4|invalid namespace pattern '<global>'");
        yield return Row(
            "<global> as a set allow entry",
            Lines(Version, "sets:", "  s:", "    allow: ['N:<global>']", "rules: []"),
            "3|invalid allow ID 'N:<global>'");
        yield return Row(
            "<global> as a set deny entry",
            Lines(Version, "sets:", "  s:", "    deny: ['N:<global>']", "rules: []"),
            "3|invalid namespace pattern '<global>'");
        yield return Row(
            "a capitalised <Global> in a layer",
            Lines(Version, "layers:", "  L:", "    namespaces: ['<Global>']", "rules: []"),
            "3|invalid namespace pattern '<Global>'");
        yield return Row(
            "<global> followed by a segment in a layer",
            Lines(Version, "layers:", "  L:", "    namespaces: ['<global>.A']", "rules: []"),
            "3|invalid namespace pattern '<global>.A'");
        yield return Row(
            "<global> after a segment in a module",
            Lines(Version, "modules:", "  M: ['A.<global>']", "rules: []"),
            "2|invalid namespace pattern 'A.<global>'");
        yield return Row(
            "a malformed <global> as a rule target",
            Lines(Version, "rules:", "  - from: '*'", "    to: ['N:<Global>']", "    principle: p"),
            "3|invalid namespace pattern '<Global>'");
    }

    private static IEnumerable<TheoryDataRow<string, string>> DenyAllowAndShapes()
    {
        yield return Row(
            "invalid layer deny ID",
            Lines(Version, "layers:", "  Domain:", "    namespaces: [A]", "    deny: ['Foo']", "rules: []"),
            "4|invalid deny ID 'Foo'");
        yield return Row(
            "deny ID with an unknown kind letter",
            Lines(Version, "layers:", "  Domain:", "    namespaces: [A]", "    deny: ['X:Foo']", "rules: []"),
            "4|invalid deny ID 'X:Foo'");
        yield return Row(
            "deny ID with an empty body",
            Lines(Version, "layers:", "  Domain:", "    namespaces: [A]", "    deny: ['T:']", "rules: []"),
            "4|invalid deny ID 'T:'");
        yield return Row(
            "invalid set deny ID",
            Lines(Version, "sets:", "  s:", "    deny: ['Q:X']", "rules: []"),
            "3|invalid deny ID 'Q:X'");
        yield return Row(
            "allow ID of a kind other than N or T",
            Lines(Version, "sets:", "  s:", "    allow: ['M:X']", "rules: []"),
            "3|invalid allow ID 'M:X'");
        yield return Row(
            "allow ID with an invalid namespace pattern",
            Lines(Version, "sets:", "  s:", "    allow: ['N:A.**']", "rules: []"),
            "3|invalid allow ID 'N:A.**'");
        yield return Row(
            "a misspelt shape",
            Lines(Version, "layers:", "  Domain:", "    namespaces: [A]", "    shapes: [agregate]", "rules: []"),
            "4|the pattern catalog has no entry 'agregate'; shapes take only aggregate or value-object");
        yield return Row(
            "a refactoring as a shape",
            Lines(Version, "layers:", "  Domain:", "    namespaces: [A]", "    shapes: [extract-method]", "rules: []"),
            "4|'extract-method' is a refactoring, not a pattern; shapes take only aggregate or value-object");
        yield return Row(
            "the same shape twice in one layer",
            Lines(Version, "layers:", "  Domain:", "    namespaces: [A]", "    shapes: [aggregate, aggregate]", "rules: []"),
            "4|duplicate shape 'aggregate' in layer 'Domain'");
        yield return Row(
            "a shape that is not a string",
            Lines(Version, "layers:", "  Domain:", "    namespaces: [A]", "    shapes: [[aggregate]]", "rules: []"),
            "4|the 'shapes' entries of layer 'Domain' must be strings");
        yield return Row(
            "shapes is not a list",
            Lines(Version, "layers:", "  Domain:", "    namespaces: [A]", "    shapes: aggregate", "rules: []"),
            "4|the 'shapes' value of layer 'Domain' must be a list");
    }

    private static IEnumerable<TheoryDataRow<string, string>> RuleReferences()
    {
        yield return Row(
            "from names nothing",
            Lines(Version, "rules:", "  - from: Nope", "    to: ['N:A']", "    principle: p"),
            "2|'Nope' is not a layer, a module or '*'");
        yield return Row(
            "an invalid from with a module placeholder is one report",
            Lines(Version, "modules:", "  M: [A]", "rules:", "  - from: Nope", "    to: ['[Module]']", "    principle: p"),
            "4|'Nope' is not a layer, a module or '*'");
        yield return Row(
            "from names a set",
            Lines(Version, "sets:", "  s:", "    allow: ['N:A']", "rules:", "  - from: s", "    to: ['N:A']", "    principle: p"),
            "5|'s' is not a layer, a module or '*'");
        yield return Row(
            "a target names nothing",
            Lines(Version, "rules:", "  - from: '*'", "    to: [Nope]", "    principle: p"),
            "3|the rule target 'Nope' names no layer, module or set");
        yield return Row(
            "an unknown packaged set",
            Lines(Version, "rules:", "  - from: '*'", "    to: ['@dotnet-nope']", "    principle: p"),
            "3|unknown packaged set '@dotnet-nope'");
        yield return Row(
            "core and host in one rule",
            Lines(Version, "rules:", "  - from: '*'", "    to: ['@dotnet-core', '@dotnet-host']", "    principle: p"),
            "3|include one of the two");
        yield return Row(
            "a placeholder from the wildcard",
            Lines(Version, "modules:", "  M: [A]", "rules:", "  - from: '*'", "    to: ['[Module]']", "    principle: p"),
            "5|the placeholder '[Module]' is only valid when 'from' is a module or a layer and 'modules' is not empty");
        yield return Row(
            "a placeholder without modules",
            Lines(Version, "layers:", "  L:", "    namespaces: [A]", "rules:", "  - from: L", "    to: ['[Other]']", "    principle: p"),
            "6|the placeholder '[Other]' is only valid");
        yield return Row(
            "an unknown placeholder",
            Lines(Version, "modules:", "  M: [A]", "rules:", "  - from: M", "    to: ['[Foo]']", "    principle: p"),
            "5|unknown placeholder '[Foo]'");
        yield return Row(
            "to needs a target",
            Lines(Version, "rules:", "  - from: '*'", "    to: []", "    principle: p"),
            "3|at least one target");
        yield return Row(
            "principle is not kebab-case",
            Lines(Version, "rules:", "  - from: '*'", "    to: ['N:A']", "    principle: Pure_Domain"),
            "4|'Pure_Domain' must be a kebab-case tag");
    }

    private static IEnumerable<TheoryDataRow<string, string>> DebtAndMetrics()
    {
        string[] rule = ["rules:", "  - from: '*'", "    to: ['N:A']", "    principle: p"];

        yield return Row(
            "debt without a reason",
            Lines([Version, .. rule, "    debt: true"]),
            "2|'debt: true' requires a 'reason'");
        yield return Row(
            "a reason without debt",
            Lines([Version, .. rule, "    reason: why"]),
            "5|'reason' requires 'debt: true'");
        yield return Row(
            "a reason with debt false",
            Lines([Version, .. rule, "    debt: false", "    reason: why"]),
            "6|'reason' requires 'debt: true'");
        yield return Row(
            "debt is not a boolean",
            Lines([Version, .. rule, "    debt: yes"]),
            "5|the 'debt' value must be a boolean");
        yield return Row(
            "metric_debt without a metric",
            Lines(Version, "rules: []", "metric_debt:", "  - project: P", "    symbol: 'T:A'"),
            "3|at least one metric");
        yield return Row(
            "a negative metric",
            Lines(Version, "rules: []", "metric_debt:", "  - project: P", "    symbol: 'T:A'", "    class_coupling: 1", "    cyclomatic_complexity: -1"),
            "6|the 'cyclomatic_complexity' value must be a non-negative integer");
        yield return Row(
            "a metric that is not an integer",
            Lines(Version, "rules: []", "metric_debt:", "  - project: P", "    symbol: 'T:A'", "    class_coupling: 1", "    depth_of_inheritance: many"),
            "6|the 'depth_of_inheritance' value must be a non-negative integer");
        yield return Row(
            "a symbol without a kind",
            Lines(Version, "rules: []", "metric_debt:", "  - project: P", "    symbol: Foo", "    class_coupling: 1"),
            "4|must be a documentation-comment ID");
        yield return Row(
            "a symbol of an unknown kind",
            Lines(Version, "rules: []", "metric_debt:", "  - project: P", "    symbol: 'N:Foo'", "    class_coupling: 1"),
            "4|must be a documentation-comment ID");
        yield return Row(
            "a symbol with an empty body",
            Lines(Version, "rules: []", "metric_debt:", "  - project: P", "    symbol: 'T:'", "    class_coupling: 1"),
            "4|must be a documentation-comment ID");
        yield return Row(
            "the same project and symbol twice",
            Lines(
                Version,
                "rules: []",
                "metric_debt:",
                "  - project: P",
                "    symbol: 'T:A'",
                "    class_coupling: 1",
                "  - project: P",
                "    symbol: 'T:A'",
                "    class_coupling: 2"),
            "6|duplicate metric_debt entry for 'P' 'T:A'");
    }

    // The base behaviour of the metric_debt keys, pinned next to the shape_debt rows: one problem per mistake, never two.
    private static IEnumerable<TheoryDataRow<string, string>> MetricDebtKeys()
    {
        yield return Row(
            "an unknown metric_debt key with a value that is not an integer",
            Lines(Version, "rules: []", "metric_debt:", "  - project: P", "    symbol: 'T:A'", "    class_coupling: 1", "    zzz: many"),
            "6|unknown key 'zzz'");
        yield return Row(
            "a known metric_debt key with a bad value is not also a missing metric",
            Lines(Version, "rules: []", "metric_debt:", "  - project: P", "    symbol: 'T:A'", "    class_coupling: many"),
            "5|the 'class_coupling' value must be a non-negative integer");
        yield return Row(
            "an empty metric_debt symbol",
            Lines(Version, "rules: []", "metric_debt:", "  - project: P", "    symbol: \"\"", "    class_coupling: 1"),
            "4|the metric_debt 'symbol' value '' must be a documentation-comment ID: 'T:', 'M:', 'P:', 'E:' or 'F:' followed by a non-empty ID");
        yield return Row(
            "a metric_debt entry after the first is not a mapping",
            Lines(Version, "rules: []", "metric_debt:", "  - project: P", "    symbol: 'T:A'", "    class_coupling: 1", "  - just text"),
            "6|the metric_debt entry #1 must be a mapping");
    }

    private static IEnumerable<TheoryDataRow<string, string>> ShapeDebt()
    {
        string[] entry = ["  - project: P", "    symbol: 'T:A'", "    rule: SYA0201"];

        yield return Row(
            "shape_debt is not a list",
            Lines(Version, "rules: []", "shape_debt: 5"),
            "2|the 'shape_debt' value must be a list");
        yield return Row(
            "a shape_debt entry is not a mapping",
            Lines(Version, "rules: []", "shape_debt:", "  - just text"),
            "3|the shape_debt entry #0 must be a mapping");
        yield return Row(
            "a shape_debt entry after the first is not a mapping",
            Lines([Version, "rules: []", "shape_debt:", .. entry, "  - just text"]),
            "6|the shape_debt entry #1 must be a mapping");
        yield return Row(
            "an unknown shape_debt key",
            Lines([Version, "rules: []", "shape_debt:", .. entry, "    zzz: 1"]),
            "6|unknown key 'zzz'");
        yield return Row(
            "a shape_debt entry without a project",
            Lines(Version, "rules: []", "shape_debt:", "  - symbol: 'T:A'", "    rule: SYA0201"),
            "3|missing required key 'project'");
        yield return Row(
            "a shape_debt entry without a symbol",
            Lines(Version, "rules: []", "shape_debt:", "  - project: P", "    rule: SYA0201"),
            "3|missing required key 'symbol'");
        yield return Row(
            "a shape_debt entry without a rule",
            Lines(Version, "rules: []", "shape_debt:", "  - project: P", "    symbol: 'T:A'"),
            "3|missing required key 'rule'");
    }

    private static IEnumerable<TheoryDataRow<string, string>> ShapeDebtValues()
    {
        string[] entry = ["  - project: P", "    symbol: 'T:A'", "    rule: SYA0201"];

        yield return Row(
            "a null shape_debt project",
            Lines(Version, "rules: []", "shape_debt:", "  - project: ~", "    symbol: 'T:A'", "    rule: SYA0201"),
            "3|the shape_debt 'project' value must be a string");
        yield return Row(
            "an empty shape_debt project",
            Lines(Version, "rules: []", "shape_debt:", "  - project: \"\"", "    symbol: 'T:A'", "    rule: SYA0201"),
            "3|the shape_debt 'project' value must be a non-empty string");
        yield return Row(
            "a shape_debt symbol without a kind",
            Lines(Version, "rules: []", "shape_debt:", "  - project: P", "    symbol: Foo", "    rule: SYA0201"),
            "4|the shape_debt 'symbol' value 'Foo' must be a documentation-comment ID: 'T:', 'M:', 'P:', 'E:' or 'F:' followed by a non-empty ID");
        yield return Row(
            "an empty shape_debt symbol",
            Lines(Version, "rules: []", "shape_debt:", "  - project: P", "    symbol: \"\"", "    rule: SYA0201"),
            "4|the shape_debt 'symbol' value '' must be a documentation-comment ID: 'T:', 'M:', 'P:', 'E:' or 'F:' followed by a non-empty ID");
        yield return Row(
            "a shape_debt symbol with an empty body",
            Lines(Version, "rules: []", "shape_debt:", "  - project: P", "    symbol: 'T:'", "    rule: SYA0201"),
            "4|the shape_debt 'symbol' value 'T:' must be a documentation-comment ID");
        yield return Row(
            "a shape_debt rule that is not a string",
            Lines(Version, "rules: []", "shape_debt:", "  - project: P", "    symbol: 'T:A'", "    rule: [SYA0201]"),
            "5|the shape_debt 'rule' value must be a string");
        yield return Row(
            "a shape_debt rule that is not a shape rule",
            Lines(Version, "rules: []", "shape_debt:", "  - project: P", "    symbol: 'T:A'", "    rule: SYA0105"),
            "5|the shape_debt rule 'SYA0105' must be SYA0201, SYA0202, SYA0203 or SYA0204");
        yield return Row(
            "a shape_debt rule that is the stale-entry rule",
            Lines(Version, "rules: []", "shape_debt:", "  - project: P", "    symbol: 'T:A'", "    rule: SYA0205"),
            "5|the shape_debt rule 'SYA0205' must be SYA0201, SYA0202, SYA0203 or SYA0204");
        yield return Row(
            "the same shape_debt project, symbol and rule twice",
            Lines([Version, "rules: []", "shape_debt:", .. entry, .. entry]),
            "6|duplicate shape_debt entry for 'T:A' and SYA0201 in project 'P'");
    }
}
