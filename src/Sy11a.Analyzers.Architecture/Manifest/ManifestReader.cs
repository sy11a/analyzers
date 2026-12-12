using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.CodeAnalysis.Text;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Sy11a.Analyzers.Architecture.Manifest;

internal sealed class ManifestReader
{
    private const string KindModule = "module";
    private const string KindLayer = "layer";
    private const string KindSet = "set";

    // The contract `PopulateFields<T>` uses to walk a debt entry's
    // children (`metric_debt` or `shape_debt`) and copy each known key
    // into the typed fields record through its `TryWith` method. The
    // constraint on `T : IDebtFields<T>` is a CRTP-style marker: the
    // implementing struct returns true from `TryWith` so generic
    // dispatch stays constrained and the helper does not need a
    // runtime type switch on `T`. The shared `project`/`symbol`
    // validation lives on the embedded `DebtKey`; `PopulateFields<T>`
    // tries `DebtKey` first, then each fields struct's own `TryWith`,
    // and reports `unknown key` itself when neither takes the key.
    private interface IDebtFields<TSelf>
        where TSelf : IDebtFields<TSelf>
    {
        bool TryWith(string key, YamlNode value, ManifestReader reader);

        DebtKey Key { get; set; }
    }

    // The `project` and `symbol` keys every `metric_debt` and
    // `shape_debt` entry carries. Both fields structs embed one of
    // these; `PopulateFields<T>` tries it first through
    // `ApplyProjectOrSymbol`, and reads its values into the
    // `Project` and `Symbol` properties when present.
    private struct DebtKey
    {
        public string? Project { get; set; }

        public string? Symbol { get; set; }

        public bool ProjectSeen { get; set; }

        public bool SymbolSeen { get; set; }

        public readonly DebtKey TryRead(string key, YamlNode value, string rootName, ManifestReader reader)
        {
            switch (key)
            {
                case "project":
                    {
                        return WithProject(value, rootName, reader);
                    }

                case "symbol":
                    {
                        return WithSymbol(value, rootName, reader);
                    }
            }

            return this;
        }

        private readonly DebtKey WithProject(YamlNode value, string rootName, ManifestReader reader)
        {
            DebtKey updated = this;
            (updated.Project, updated.ProjectSeen) = ReadRequiredString(value, rootName, "project", reader);
            return updated;
        }

        private readonly DebtKey WithSymbol(YamlNode value, string rootName, ManifestReader reader)
        {
            DebtKey updated = this;
            (updated.Symbol, updated.SymbolSeen) = ReadSymbol(value, rootName, reader);
            return updated;
        }

        private static (string? Value, bool Seen) ReadSymbol(YamlNode value, string rootName, ManifestReader reader)
        {
            string? symbol = Scalar(value);
            if (symbol is null)
            {
                reader.AddProblem(value, $"the {rootName} 'symbol' value must be a string");
            }
            else if (!IsDocumentationCommentId(symbol))
            {
                reader.AddProblem(value, $"the {rootName} 'symbol' value '{symbol}' must be a documentation-comment ID: 'T:', 'M:', 'P:', 'E:' or 'F:' followed by a non-empty ID");
            }

            return (symbol, true);
        }

        private static (string? Value, bool Seen) ReadRequiredString(YamlNode value, string rootName, string keyName, ManifestReader reader)
        {
            string? candidate = Scalar(value);
            if (candidate is null)
            {
                reader.AddProblem(value, $"the {rootName} '{keyName}' value must be a string");
            }
            else if (candidate.Length is 0)
            {
                reader.AddProblem(value, $"the {rootName} '{keyName}' value must be a non-empty string");
            }

            return (candidate, true);
        }
    }

    private readonly string _path;
    private readonly Dictionary<string, string> _names = [with(StringComparer.Ordinal)];
    private readonly List<ManifestModule> _modules = [];
    private readonly List<ManifestLayer> _layers = [];
    private readonly List<ManifestSet> _sets = [];
    private readonly List<ManifestRule> _rules = [];
    private readonly ManifestDebtBuilder _debt = new();
    private YamlNode? _rulesNode;
    private YamlNode? _metricDebtNode;
    private YamlNode? _shapeDebtNode;
    private string? _style;
    private bool _versionSeen;

    internal ManifestReader(string path) => _path = path;

    internal List<ManifestProblem> Problems { get; } = [];

    internal void ReadRoot(YamlMappingNode root)
    {
        foreach (KeyValuePair<YamlNode, YamlNode> pair in root.Children)
        {
            if (Key(pair.Key) is not { } key)
            {
                AddProblem(pair.Key, "the manifest keys must be strings");
                continue;
            }

            ReadRootKey(key, pair.Key, pair.Value);
        }

        FinishRoot(root);
    }

    internal ArchitectureManifest Build()
    {
        return new ArchitectureManifest(
            _path,
            1,
            _style,
            [.. _modules],
            [.. _layers],
            [.. _sets],
            [.. _rules],
            _debt.ToManifestDebt());
    }

    internal void AddProblem(YamlNode node, string message) => Problems.Add(new ManifestProblem(message, Span(node)));

    private void AddProblemAtStart(YamlNode node, string message) => Problems.Add(new ManifestProblem(message, Span(node.Start, node.Start)));

    private void ReadRootKey(string key, YamlNode keyNode, YamlNode value)
    {
        switch (key)
        {
            case "version":
                {
                    _versionSeen = true;
                    ReadVersion(value);
                    break;
                }

            case "style":
                {
                    ReadStyle(value);
                    break;
                }

            case "modules":
                {
                    ReadModules(value);
                    break;
                }

            case "layers":
                {
                    ReadLayers(value);
                    break;
                }

            case "sets":
                {
                    ReadSets(value);
                    break;
                }

            case "rules":
                {
                    _rulesNode = value;
                    break;
                }

            case "metric_debt":
                {
                    _metricDebtNode = value;
                    break;
                }

            case "shape_debt":
                {
                    _shapeDebtNode = value;
                    break;
                }

            default:
                {
                    AddProblem(keyNode, $"unknown key '{key}'");
                    break;
                }
        }
    }

    private void FinishRoot(YamlMappingNode root)
    {
        if (!_versionSeen)
        {
            AddProblemAtStart(root, "missing required key 'version'");
        }

        if (_rulesNode is null)
        {
            AddProblemAtStart(root, "missing required key 'rules'");
        }
        else
        {
            ReadRules(_rulesNode);
        }

        ReadOptional<MetricFields>(_metricDebtNode, "metric_debt", (fields, seen, entry) => ReadMetricDebtEntry(fields, seen, entry));
        ReadOptional<ShapeDebtFields>(_shapeDebtNode, "shape_debt", (fields, seen, entry) => ReadShapeDebtEntry(fields, seen, entry));
    }

    private void ReadOptional<T>(YamlNode? node, string keyName, Action<T, HashSet<string>, YamlMappingNode> readEntry)
        where T : struct, IDebtFields<T>
    {
        if (node is null)
        {
            return;
        }

        ReadDebtSequence<T>(node, keyName, readEntry);
    }

    private void ReadVersion(YamlNode value)
    {
        if (value is not YamlScalarNode scalar || scalar.Value is null || scalar.Style is not ScalarStyle.Plain
            || !int.TryParse(scalar.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int version))
        {
            AddProblem(value, "the 'version' value must be an integer");
            return;
        }

        if (version is 1)
        {
            return;
        }

        AddProblem(value, "the 'version' value must be 1");
    }

    private void ReadStyle(YamlNode value)
    {
        if (Scalar(value) is not { } style)
        {
            AddProblem(value, "the 'style' value must be a string");
            return;
        }

        _style = style;
    }

    private void ReadModules(YamlNode value)
    {
        if (value is not YamlMappingNode map)
        {
            AddProblem(value, "the 'modules' value must be a mapping");
            return;
        }

        foreach (KeyValuePair<YamlNode, YamlNode> pair in map.Children)
        {
            if (ReadName(pair.Key, KindModule) is not { } name)
            {
                continue;
            }

            List<NamespacePattern> patterns = [];
            if (ReadNamespaceList(pair.Value, $"module '{name}'", patterns) && IsEmptyList(pair.Value))
            {
                AddProblem(pair.Value, $"the module '{name}' must list at least one namespace pattern");
            }

            _modules.Add(new ManifestModule(name, [.. patterns]));
        }
    }

    private void ReadLayers(YamlNode value)
    {
        if (value is not YamlMappingNode map)
        {
            AddProblem(value, "the 'layers' value must be a mapping");
            return;
        }

        foreach (KeyValuePair<YamlNode, YamlNode> pair in map.Children)
        {
            if (ReadName(pair.Key, KindLayer) is not { } name)
            {
                continue;
            }

            if (pair.Value is not YamlMappingNode entry)
            {
                AddProblem(pair.Value, $"the layer '{name}' entry must be a mapping");
                continue;
            }

            _layers.Add(ReadLayerEntry(name, entry));
        }
    }

    private ManifestLayer ReadLayerEntry(string name, YamlMappingNode entry)
    {
        List<NamespacePattern> namespaces = [];
        List<string> deny = [];
        List<string> shapes = [];
        YamlNode? namespacesNode = null;

        foreach (KeyValuePair<YamlNode, YamlNode> pair in entry.Children)
        {
            if (Key(pair.Key) is not { } key)
            {
                AddProblem(pair.Key, "the layer entry keys must be strings");
                continue;
            }

            switch (key)
            {
                case "namespaces":
                    {
                        namespacesNode = pair.Value;
                        _ = ReadNamespaceList(pair.Value, $"layer '{name}'", namespaces);
                        break;
                    }

                case "deny":
                    {
                        ReadDenyList(pair.Value, $"layer '{name}'", deny);
                        break;
                    }

                case "shapes":
                    {
                        ReadShapes(pair.Value, name, shapes);
                        break;
                    }

                default:
                    {
                        AddProblem(pair.Key, $"unknown key '{key}'");
                        break;
                    }
            }
        }

        if (namespacesNode is null)
        {
            AddProblemAtStart(entry, "missing required key 'namespaces'");
        }
        else if (IsEmptyList(namespacesNode))
        {
            AddProblem(namespacesNode, $"the layer '{name}' must list at least one namespace pattern");
        }

        return new ManifestLayer(
            name,
            [.. namespaces],
            [.. deny],
            [.. shapes]);
    }

    private void ReadSets(YamlNode value)
    {
        if (value is not YamlMappingNode map)
        {
            AddProblem(value, "the 'sets' value must be a mapping");
            return;
        }

        foreach (KeyValuePair<YamlNode, YamlNode> pair in map.Children)
        {
            if (ReadName(pair.Key, KindSet) is not { } name)
            {
                continue;
            }

            if (pair.Value is not YamlMappingNode entry)
            {
                AddProblem(pair.Value, $"the set '{name}' entry must be a mapping");
                continue;
            }

            List<ManifestAllowEntry> allow = [];
            List<string> deny = [];
            foreach (KeyValuePair<YamlNode, YamlNode> child in entry.Children)
            {
                if (Key(child.Key) is not { } key)
                {
                    AddProblem(child.Key, "the set entry keys must be strings");
                    continue;
                }

                switch (key)
                {
                    case "allow":
                        {
                            ReadAllowList(child.Value, name, allow);
                            break;
                        }

                    case "deny":
                        {
                            ReadDenyList(child.Value, $"set '{name}'", deny);
                            break;
                        }

                    default:
                        {
                            AddProblem(child.Key, $"unknown key '{key}'");
                            break;
                        }
                }
            }

            _sets.Add(new ManifestSet(name, [.. allow], [.. deny]));
        }
    }

    private bool ReadNamespaceList(YamlNode value, string owner, List<NamespacePattern> patterns)
    {
        if (value is not YamlSequenceNode sequence)
        {
            AddProblem(value, $"the namespace patterns of {owner} must be a list");
            return false;
        }

        foreach (YamlNode item in sequence.Children)
        {
            if (Scalar(item) is not { } text)
            {
                AddProblem(item, $"the namespace patterns of {owner} must be strings");
                continue;
            }

            if (NamespacePattern.TryParse(text, allowGlobal: true, span: Span(item), out NamespacePattern? pattern) && pattern is not null)
            {
                patterns.Add(pattern);
            }
            else
            {
                AddProblem(item, InvalidPatternMessage(text));
            }
        }

        return true;
    }

    private void ReadShapes(YamlNode value, string layerName, List<string> shapes)
    {
        if (value is not YamlSequenceNode sequence)
        {
            AddProblem(value, $"the 'shapes' value of layer '{layerName}' must be a list");
            return;
        }

        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (YamlNode item in sequence.Children)
        {
            if (Scalar(item) is not { } shape)
            {
                AddProblem(item, $"the 'shapes' entries of layer '{layerName}' must be strings");
                continue;
            }

            if (ShapeNames.AllSet.Contains(shape))
            {
                if (!seen.Add(shape))
                {
                    AddProblem(item, $"duplicate shape '{shape}' in layer '{layerName}'");
                }

                shapes.Add(shape);
                continue;
            }

            if (ShapeNames.Refactorings.Contains(shape))
            {
                AddProblem(item, $"'{shape}' is a refactoring, not a pattern; shapes take only aggregate or value-object");
                continue;
            }

            AddProblem(item, $"the pattern catalog has no entry '{shape}'; shapes take only aggregate or value-object");
        }
    }

    private void ReadAllowList(YamlNode value, string setName, List<ManifestAllowEntry> allow)
    {
        if (value is not YamlSequenceNode sequence)
        {
            AddProblem(value, $"the 'allow' value of set '{setName}' must be a list");
            return;
        }

        foreach (YamlNode item in sequence.Children)
        {
            if (Scalar(item) is not { } id)
            {
                AddProblem(item, $"the 'allow' entries of set '{setName}' must be strings");
                continue;
            }

            if (!IsValidAllowId(id))
            {
                AddProblem(item, $"invalid allow ID '{id}': expected 'N:' followed by a namespace pattern or 'T:' followed by a non-empty ID");
                continue;
            }

            allow.Add(AllowEntry(id));
        }
    }

    internal static ManifestAllowEntry AllowEntry(string id)
    {
        NamespacePattern? pattern = null;
        if (id.StartsWith("N:", StringComparison.Ordinal))
        {
            _ = NamespacePattern.TryParse(id.Substring(2), out NamespacePattern? parsed);
            pattern = parsed;
        }

        return new ManifestAllowEntry(id, pattern);
    }

    private void ReadDenyList(YamlNode value, string owner, List<string> deny)
    {
        if (value is not YamlSequenceNode sequence)
        {
            AddProblem(value, $"the 'deny' value of {owner} must be a list");
            return;
        }

        foreach (YamlNode item in sequence.Children)
        {
            if (Scalar(item) is not { } id)
            {
                AddProblem(item, $"the 'deny' entries of {owner} must be strings");
                continue;
            }

            if (!IsValidDenyId(id))
            {
                AddProblem(item, $"invalid deny ID '{id}': expected 'T:', 'M:', 'P:', 'F:', 'E:' or 'N:' followed by a non-empty ID");
                continue;
            }

            if (id.StartsWith("N:", StringComparison.Ordinal) && !NamespacePattern.TryParse(id.Substring(2), out _))
            {
                AddProblem(item, InvalidPatternMessage(id.Substring(2)));
                continue;
            }

            deny.Add(id);
        }
    }

    private void ReadRules(YamlNode value) => ForEachMapping(value, "rules", "rule", entry => ReadRule(entry));

    private void ReadRule(YamlMappingNode entry)
    {
        RuleFields fields = default;
        fields.Targets.Entries = [];
        foreach (KeyValuePair<YamlNode, YamlNode> pair in entry.Children)
        {
            if (Key(pair.Key) is not { } key)
            {
                AddProblem(pair.Key, "the rule keys must be strings");
                continue;
            }

            fields = fields.With(key, pair.Key, pair.Value, this);
        }

        ReadRuleFields(entry, fields);
    }

    private void ReadRuleFields(YamlMappingNode entry, RuleFields fields)
    {
        ValidateFromField(entry, fields, out bool fromValid, out bool fromIsModuleOrLayer);

        if (!fields.ToSeen)
        {
            AddProblemAtStart(entry, "missing required key 'to'");
        }
        else if (fields.ToNode is { } toNode)
        {
            ReadTargets(toNode, fromValid, fromIsModuleOrLayer, ref fields.Targets);
        }

        ValidatePrincipleField(entry, fields);
        ValidateDebtReason(entry, fields);

        _rules.Add(new ManifestRule(
            fields.From ?? string.Empty,
            [.. fields.Targets.Entries],
            fields.Principle ?? string.Empty,
            fields.Debt,
            fields.Reason,
            Span(entry)));
    }

    private void ValidateFromField(YamlMappingNode entry, RuleFields fields, out bool fromValid, out bool fromIsModuleOrLayer)
    {
        fromValid = false;
        fromIsModuleOrLayer = false;
        if (!fields.FromSeen)
        {
            AddProblemAtStart(entry, "missing required key 'from'");
            return;
        }

        if (fields.From is not { } from || fields.FromNode is not { } fromNode)
        {
            return;
        }

        fromValid = IsValidFrom(from, out fromIsModuleOrLayer);
        if (fromValid)
        {
            return;
        }

        AddProblem(fromNode, $"the rule 'from' value '{from}' is not a layer, a module or '*'");
    }

    private void ValidatePrincipleField(YamlMappingNode entry, RuleFields fields)
    {
        if (!fields.PrincipleSeen)
        {
            AddProblemAtStart(entry, "missing required key 'principle'");
            return;
        }

        if (fields.Principle is not { } principle || fields.PrincipleNode is not { } principleNode)
        {
            return;
        }

        if (IsKebabCase(principle))
        {
            return;
        }

        AddProblem(principleNode, $"the 'principle' value '{principle}' must be a kebab-case tag");
    }

    private void ValidateDebtReason(YamlMappingNode entry, RuleFields fields)
    {
        if (fields.DebtInvalid)
        {
            return;
        }

        if (fields.Debt && !fields.ReasonSeen)
        {
            AddProblem(fields.ReasonNode ?? entry, "'debt: true' requires a 'reason'");
        }
        else if (fields.ReasonSeen && fields.Reason is { Length: > 0 } && !fields.Debt)
        {
            AddProblem(fields.ReasonNode ?? entry, "'reason' requires 'debt: true'");
        }
    }

    private bool IsValidFrom(string from, out bool fromIsModuleOrLayer)
    {
        fromIsModuleOrLayer = from is not "*" && _names.TryGetValue(from, out string? kind) && kind is KindModule or KindLayer;
        return from is "*" || fromIsModuleOrLayer;
    }

    private void ReadTargets(YamlNode to, bool fromValid, bool fromIsModuleOrLayer, ref RuleTargets targets)
    {
        if (to is not YamlSequenceNode sequence)
        {
            AddProblem(to, "the rule 'to' value must be a list");
            return;
        }

        if (sequence.Children.Count is 0)
        {
            AddProblem(to, "the rule 'to' list must have at least one target");
            return;
        }

        foreach (YamlNode item in sequence.Children)
        {
            if (Scalar(item) is not { } text)
            {
                AddProblem(item, "the rule 'to' entries must be strings");
                continue;
            }

            if (text.Length is 0)
            {
                AddProblem(item, "the rule 'to' entries must be non-empty strings");
                continue;
            }

            switch (text[0])
            {
                case '@':
                    {
                        ReadPackagedSetTarget(item, text, ref targets);
                        break;
                    }

                case '[':
                    {
                        ReadPlaceholderTarget(item, text, fromValid, fromIsModuleOrLayer, ref targets);
                        break;
                    }

                default:
                    {
                        ReadNameTarget(item, text, ref targets);
                        break;
                    }
            }
        }

        if (!targets.HasCore || !targets.HasHost)
        {
            return;
        }

        AddProblem(to, "the rule targets both '@dotnet-core' and '@dotnet-host': include one of the two");
    }

    private void ReadPackagedSetTarget(YamlNode item, string text, ref RuleTargets targets)
    {
        string setName = text.Substring(1);
        if (setName is not (ManifestParser.CorePackagedSet or ManifestParser.HostPackagedSet)
            || !ManifestParser.TryGetPackagedSet(setName, out _))
        {
            AddProblem(item, $"unknown packaged set '{text}': only '@dotnet-core' and '@dotnet-host' exist");
            return;
        }

        targets.Entries.Add(new RuleTarget(RuleTargetKind.PackagedSet, setName, Span(item)));
        targets.HasCore |= setName is ManifestParser.CorePackagedSet;
        targets.HasHost |= setName is ManifestParser.HostPackagedSet;
    }

    private void ReadPlaceholderTarget(YamlNode item, string text, bool fromValid, bool fromIsModuleOrLayer, ref RuleTargets targets)
    {
        if (text is not ("[Module]" or "[Other]"))
        {
            AddProblem(item, $"unknown placeholder '{text}': only '[Module]' and '[Other]' are defined");
            return;
        }

        if (!fromValid)
        {
            return;
        }

        if (!fromIsModuleOrLayer || _modules.Count is 0)
        {
            AddProblem(item, $"the placeholder '{text}' is only valid when 'from' is a module or a layer and 'modules' is not empty");
            return;
        }

        RuleTargetKind kind = text is "[Module]" ? RuleTargetKind.ModulePlaceholder : RuleTargetKind.OtherPlaceholder;
        targets.Entries.Add(new RuleTarget(kind, text, Span(item)));
    }

    private void ReadNameTarget(YamlNode item, string text, ref RuleTargets targets)
    {
        if (text.StartsWith("N:", StringComparison.Ordinal))
        {
            string pattern = text.Substring(2);
            if (NamespacePattern.TryParse(pattern, out NamespacePattern? parsed) && parsed is not null)
            {
                targets.Entries.Add(new RuleTarget(RuleTargetKind.NamespacePattern, parsed.Pattern, Span(item), parsed));
            }
            else
            {
                AddProblem(item, InvalidPatternMessage(pattern));
            }

            return;
        }

        if (_names.TryGetValue(text, out string? kind))
        {
            RuleTargetKind targetKind = kind switch
            {
                KindLayer => RuleTargetKind.Layer,
                KindModule => RuleTargetKind.Module,
                _ => RuleTargetKind.Set,
            };
            targets.Entries.Add(new RuleTarget(targetKind, text, Span(item)));
            return;
        }

        AddProblem(item, $"the rule target '{text}' names no layer, module or set defined in the manifest");
    }

    private void ReadMetricDebtEntry(MetricFields fields, HashSet<string> seen, YamlMappingNode entry)
    {
        if (!fields.MetricSeen)
        {
            AddProblem(entry, "the metric_debt entry must set at least one metric: cyclomatic_complexity, maintainability_index, class_coupling, depth_of_inheritance");
        }

        if (fields.Key.Project is null || fields.Key.Symbol is null)
        {
            return;
        }

        string key = string.Join("|", fields.Key.Project, fields.Key.Symbol);
        CheckDebtDuplicate(seen, key, entry, $"duplicate metric_debt entry for '{fields.Key.Project}' '{fields.Key.Symbol}'");

        _debt.Add(new MetricDebtEntry(
            fields.Key.Project,
            fields.Key.Symbol,
            fields.CyclomaticComplexity,
            fields.MaintainabilityIndex,
            fields.ClassCoupling,
            fields.DepthOfInheritance,
            Span(entry)));
    }

    // The `shape_debt` reader: SYA0201..SYA0204 entries in the manifest
    // (case 0005 step 4 D1, R-032). A `rule` entry is required, and
    // the symbol is a documentation-comment ID, so the entry-level
    // validation diverges from `metric_debt` here; the per-key
    // scaffolding (sequence walk, presence check, duplicate check,
    // shared `DebtKey` read) goes through `ReadDebtSequence` and
    // `ReadAndValidateDebtEntry`.
    private void ReadShapeDebtEntry(ShapeDebtFields fields, HashSet<string> seen, YamlMappingNode entry)
    {
        RequireDebtField(entry, fields.RuleSeen, "missing required key 'rule'");
        if (fields.Key.Project is null || fields.Key.Symbol is null || fields.Rule is null)
        {
            return;
        }

        string dedupeKey = string.Join("|", fields.Key.Project, fields.Key.Symbol, fields.Rule);
        CheckDebtDuplicate(seen, dedupeKey, entry, $"duplicate shape_debt entry for '{fields.Key.Symbol}' and {fields.Rule} in project '{fields.Key.Project}'");

        _debt.Add(new ShapeDebtEntry(fields.Key.Project, fields.Key.Symbol, fields.Rule, Span(entry)));
    }

    // The shared scaffold of the two debt entry readers (case 0005
    // step 4 D1): populate the typed fields record and run the
    // `project`/`symbol` presence check. The two readers diverge from
    // here — the shape reader adds a `rule` presence check, the metric
    // reader adds the `MetricSeen` validation — so the rest of each
    // method stays in the caller.
    private T ReadAndValidateDebtEntry<T>(YamlMappingNode entry, string rootName)
        where T : struct, IDebtFields<T>
    {
        T fields = PopulateFields<T>(entry, rootName);
        ValidateDebtProjectAndSymbol(entry, fields.Key.ProjectSeen, fields.Key.SymbolSeen);
        return fields;
    }

    private void CheckDebtDuplicate(HashSet<string> seen, string key, YamlNode entry, string message)
    {
        if (seen.Add(key))
        {
            return;
        }

        AddProblem(entry, message);
    }

    // The shared scaffold for `metric_debt` and `shape_debt` (case
    // 0005 step 4 D1): both root keys are YAML sequences of mappings,
    // each mapping is one debt entry; the sequence scaffolding is
    // identical apart from the root key name in the error messages
    // and the entry reader, so it lives here once. The sequence
    // type check and the "must be a list" message are in
    // `ForEachMapping`, where every caller would otherwise repeat
    // them.
    private void ReadDebtSequence<T>(
        YamlNode value,
        string keyName,
        Action<T, HashSet<string>, YamlMappingNode> readEntry)
        where T : struct, IDebtFields<T>
    {
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        ForEachMapping(value, keyName, keyName + " entry", entry =>
        {
            T fields = ReadAndValidateDebtEntry<T>(entry, keyName);
            readEntry(fields, seen, entry);
        });
    }

    // Walks a sequence of mappings under `keyName`, reports the
    // type-correctness problem for any non-mapping entry, and hands
    // each mapping off to `action`. `ReadRules` and `ReadDebtSequence`
    // both wrap this; the error wording is the only thing that
    // varies and it lives inside.
    private void ForEachMapping(YamlNode value, string keyName, string entryName, Action<YamlMappingNode> action)
    {
        if (value is not YamlSequenceNode sequence)
        {
            AddProblem(value, $"the '{keyName}' value must be a list");
            return;
        }

        for (int i = 0; i < sequence.Children.Count; i++)
        {
            if (sequence.Children[i] is not YamlMappingNode entry)
            {
                AddProblem(sequence.Children[i], $"the {entryName} #{i.ToString(CultureInfo.InvariantCulture)} must be a mapping");
                continue;
            }

            action(entry);
        }
    }

    // Walks the entry's children, tries the embedded `DebtKey` first
    // (it owns `project` and `symbol`), then the fields struct's own
    // `TryWith` for its own keys, and reports a malformed-key problem
    // for any key that is not a string. `unknown key` is reported
    // here when neither handler takes the key, so the two structs do
    // not repeat the head and tail of their old `With` method.
    private T PopulateFields<T>(YamlMappingNode entry, string keyName)
        where T : struct, IDebtFields<T>
    {
        T fields = default;
        foreach (KeyValuePair<YamlNode, YamlNode> pair in entry.Children)
        {
            if (Key(pair.Key) is not { } key)
            {
                AddProblem(pair.Key, $"the {keyName} entry keys must be strings");
                continue;
            }

            DebtKey next = fields.Key;
            if (ApplyProjectOrSymbol(ref next, key, pair.Value, keyName, this))
            {
                fields.Key = next;
                continue;
            }

            if (fields.TryWith(key, pair.Value, this))
            {
                continue;
            }

            AddProblem(pair.Key, $"unknown key '{key}'");
        }

        return fields;
    }

    // The shared `project` and `symbol` presence check both debt
    // entries run (case 0005 step 4 D1, R-032). `symbol` is a
    // documentation-comment id (the metric_debt rule); the
    // validation is one line each.
    private void ValidateDebtProjectAndSymbol(YamlMappingNode entry, bool projectSeen, bool symbolSeen)
    {
        RequireDebtField(entry, projectSeen, "missing required key 'project'");
        RequireDebtField(entry, symbolSeen, "missing required key 'symbol'");
    }

    private void RequireDebtField(YamlMappingNode entry, bool seen, string message)
    {
        if (seen)
        {
            return;
        }

        AddProblemAtStart(entry, message);
    }

    internal int? ReadMetric(YamlNode value, string key)
    {
        if (value is not YamlScalarNode scalar || scalar.Value is null || scalar.Style is not ScalarStyle.Plain
            || !int.TryParse(scalar.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            || number < 0)
        {
            AddProblem(value, $"the '{key}' value must be a non-negative integer");
            return null;
        }

        return number;
    }

    private string? ReadName(YamlNode keyNode, string kind)
    {
        if (keyNode is not YamlScalarNode key || key.Value is null)
        {
            AddProblem(keyNode, $"the '{kind}s' keys must be strings");
            return null;
        }

        string candidate = key.Value;
        if (!IsValidName(candidate))
        {
            AddProblem(keyNode, $"invalid name '{candidate}': names must match [A-Za-z][A-Za-z0-9_-]*");
            return null;
        }

        if (_names.TryGetValue(candidate, out string? existingKind))
        {
            AddProblem(keyNode, $"duplicate name '{candidate}': it is already defined as a {existingKind}");
            return null;
        }

        _names.Add(candidate, kind);
        return candidate;
    }

    internal static LinePositionSpan Span(YamlNode node)
    {
        Mark end = node.End;
        if (node is YamlMappingNode or YamlSequenceNode)
        {
            foreach (YamlNode inner in node.AllNodes)
            {
                Mark innerEnd = inner.End;
                if (innerEnd.Line > end.Line || (innerEnd.Line == end.Line && innerEnd.Column > end.Column))
                {
                    end = innerEnd;
                }
            }
        }

        return Span(node.Start, end);
    }

    private static bool IsEmptyList(YamlNode node) => node is YamlSequenceNode { Children.Count: 0 };

    private static LinePositionSpan Span(Mark start, Mark end) => new(new LinePosition((int)Math.Max(start.Line, 1) - 1, (int)Math.Max(start.Column, 1) - 1), new LinePosition((int)Math.Max(end.Line, 1) - 1, (int)Math.Max(end.Column, 1) - 1));

    internal static string? Scalar(YamlNode node)
    {
        if (node is not YamlScalarNode scalar)
        {
            return null;
        }

        return scalar.Style is ScalarStyle.Plain && scalar.Value is null or "" or "~" or "null" or "Null" or "NULL"
            ? null
            : scalar.Value;
    }

    internal static string? Key(YamlNode node) => node is YamlScalarNode { Value: not null } scalar ? scalar.Value : null;

    private static string InvalidPatternMessage(string pattern) =>
        $"invalid namespace pattern '{pattern}': use dot-separated identifiers, a segment may be '*', and only a trailing '.*' includes sub-namespaces";

    private static bool IsValidName(string name)
    {
        if (name.Length is 0)
        {
            return false;
        }

        if (name[0] is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z')))
        {
            return false;
        }

        for (int i = 1; i < name.Length; i++)
        {
            char c = name[i];
            if (c is not ('_' or '-' or (>= '0' and <= '9') or (>= 'A' and <= 'Z') or (>= 'a' and <= 'z')))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsValidDenyId(string id)
    {
        if (id.Length <= 2 || id[1] is not ':')
        {
            return false;
        }

        return id[0] is 'T' or 'M' or 'P' or 'F' or 'E' or 'N';
    }

    internal static bool IsValidAllowId(string id)
    {
        if (id.Length <= 2 || id[1] is not ':')
        {
            return false;
        }

        return id[0] switch
        {
            'N' => NamespacePattern.TryParse(id.Substring(2), out _),
            'T' => true,
            _ => false,
        };
    }

    private static bool IsKebabCase(string value)
    {
        int partLength = 0;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c is '-')
            {
                if (partLength is 0)
                {
                    return false;
                }

                partLength = 0;
                continue;
            }

            if (c is >= 'a' and <= 'z')
            {
                partLength++;
                continue;
            }

            if (c is >= '0' and <= '9')
            {
                partLength++;
                continue;
            }

            return false;
        }

        return partLength > 0;
    }

    private struct RuleFields
    {
        public string? From;
        public YamlNode? FromNode;
        public YamlNode? ToNode;
        public string? Principle;
        public YamlNode? PrincipleNode;
        public string? Reason;
        public YamlNode? ReasonNode;
        public bool Debt;
        public bool DebtInvalid;
        public bool ReasonSeen;
        public bool FromSeen;
        public bool ToSeen;
        public bool PrincipleSeen;
        public RuleTargets Targets;

        public RuleFields With(string key, YamlNode keyNode, YamlNode value, ManifestReader reader)
        {
            switch (key)
            {
                case "from":
                    return WithFrom(value, reader);
                case "to":
                    {
                        ToSeen = true;
                        ToNode = value;
                        return this;
                    }

                case "principle":
                    return WithPrinciple(value, reader);
                case "debt":
                    return WithDebt(value, reader);
                case "reason":
                    return WithReason(value, reader);
                default:
                    {
                        reader.AddProblem(keyNode, $"unknown key '{key}'");
                        return this;
                    }
            }
        }

        private readonly RuleFields WithFrom(YamlNode value, ManifestReader reader)
        {
            RuleFields updated = this;
            (updated.From, updated.FromNode, updated.FromSeen) = ReadRuleText("from", value, reader);
            return updated;
        }

        private readonly RuleFields WithPrinciple(YamlNode value, ManifestReader reader)
        {
            RuleFields updated = this;
            (updated.Principle, updated.PrincipleNode, updated.PrincipleSeen) = ReadRuleText("principle", value, reader);
            return updated;
        }

        private RuleFields WithDebt(YamlNode value, ManifestReader reader)
        {
            if (value is YamlScalarNode scalar && scalar.Style is ScalarStyle.Plain
                && scalar.Value is "true" or "True" or "TRUE" or "false" or "False" or "FALSE")
            {
                Debt = scalar.Value is "true" or "True" or "TRUE";
            }
            else
            {
                DebtInvalid = true;
                reader.AddProblem(value, "the 'debt' value must be a boolean");
            }

            return this;
        }

        private readonly RuleFields WithReason(YamlNode value, ManifestReader reader)
        {
            RuleFields updated = this;
            (updated.Reason, updated.ReasonNode, updated.ReasonSeen) = ReadRuleText("reason", value, reader);
            if (updated.Reason is { Length: 0 })
            {
                reader.AddProblem(value, "the rule 'reason' value must be a non-empty string");
            }

            return updated;
        }

        private static (string? Text, YamlNode Node, bool Seen) ReadRuleText(string key, YamlNode value, ManifestReader reader)
        {
            string? text = ManifestReader.Scalar(value);
            if (text is null)
            {
                reader.AddProblem(value, $"the rule '{key}' value must be a string");
            }

            return (text, value, true);
        }
    }

    private struct RuleTargets
    {
        public List<RuleTarget> Entries;
        public bool HasCore;
        public bool HasHost;
    }

    // The metric_debt fields record. `TryWith` handles the four metric
    // keys (the embedded `DebtKey` handles `project`/`symbol` via
    // `PopulateFields`). Callers read `Project` and `Symbol` off
    // `fields.Key` (the same place the reader puts them).
    private struct MetricFields : IDebtFields<MetricFields>
    {
        public DebtKey Key { get; set; }

        public int? CyclomaticComplexity { get; set; }

        public int? MaintainabilityIndex { get; set; }

        public int? ClassCoupling { get; set; }

        public int? DepthOfInheritance { get; set; }

        public bool MetricSeen { get; set; }

        public bool TryWith(string key, YamlNode value, ManifestReader reader)
        {
            switch (key)
            {
                case "cyclomatic_complexity":
                    {
                        CyclomaticComplexity = reader.ReadMetric(value, key);
                        break;
                    }

                case "maintainability_index":
                    {
                        MaintainabilityIndex = reader.ReadMetric(value, key);
                        break;
                    }

                case "class_coupling":
                    {
                        ClassCoupling = reader.ReadMetric(value, key);
                        break;
                    }

                case "depth_of_inheritance":
                    {
                        DepthOfInheritance = reader.ReadMetric(value, key);
                        break;
                    }

                default:
                    return false;
            }

            MetricSeen = true;
            return true;
        }
    }

    // The shape_debt fields record. `TryWith` handles `rule` (the
    // embedded `DebtKey` handles `project`/`symbol` via
    // `PopulateFields`). Callers read `Project` and `Symbol` off
    // `fields.Key`.
    private struct ShapeDebtFields : IDebtFields<ShapeDebtFields>
    {
        public DebtKey Key { get; set; }

        public string? Rule { get; set; }

        public bool RuleSeen { get; set; }

        public bool TryWith(string key, YamlNode value, ManifestReader reader)
        {
            if (key is not "rule")
            {
                return false;
            }

            RuleSeen = true;
            Rule = Scalar(value);
            if (Rule is null)
            {
                reader.AddProblem(value, "the shape_debt 'rule' value must be a string");
            }
            else if (Rule is not ("SYA0201" or "SYA0202" or "SYA0203" or "SYA0204"))
            {
                reader.AddProblem(value, $"the shape_debt rule '{Rule}' must be SYA0201, SYA0202, SYA0203 or SYA0204");
            }

            return true;
        }
    }

    // Reused by metric_debt and shape_debt: a documentation-comment ID
    // begins with a kind letter (`T`, `M`, `P`, `E`, `F`), a colon at
    // position 1, and at least one more character. The check
    // intentionally does NOT validate the body; the reader hands every
    // ID to the analyzer as-is, and only the analyzer looks it up
    // against the current Compilation.
    private static bool IsDocumentationCommentId(string value)
        => value.Length > 2 && value[1] is ':' && value[0] is 'T' or 'M' or 'P' or 'E' or 'F';

    // The `project` and `symbol` keys both `metric_debt` and
    // `shape_debt` entries carry. `PopulateFields` calls this helper first;
    // a `true` return means the entry's key was `project` or `symbol` and the
    // reader has updated the supplied `DebtKey` accordingly.
    private static bool ApplyProjectOrSymbol(ref DebtKey target, string yamlKey, YamlNode value, string rootName, ManifestReader reader)
    {
        if (yamlKey is not ("project" or "symbol"))
        {
            return false;
        }

        target = target.TryRead(yamlKey, value, rootName, reader);
        return true;
    }
}
