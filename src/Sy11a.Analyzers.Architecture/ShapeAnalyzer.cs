using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Analyzers.Architecture;

// The SYA02xx shape rules (case 0005 step 4 D2, R-030, R-032, S-4,
// S-5). SYA0201..SYA0204 fire on each named type that lives in a
// shaped layer (its containing namespace matches a layer's
// `namespaces` patterns and that layer lists a shape the type
// carries); SYA0205 is the stale-shape-debt check at compilation
// end.
//
// Severity Error, category "Architecture",
// `WellKnownDiagnosticTags.CompilationEnd` on every diagnostic. The
// gate (R-031) silences every SYA rule when the manifest is invalid,
// so a SYA0901 already silences this analyzer (S-5); the
// compilation-start action returns when the manifest is null, or
// when no layer has shapes AND the manifest has no `shape_debt`
// entry (a stale shape_debt entry whose rule no longer fires is
// still SYA0205, so the compilation-end stale check runs when any
// `shape_debt` is present even with no shapes).
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ShapeAnalyzer : DiagnosticAnalyzer
{
    // The five SYA02xx rules (case 0005 step 4 D1, R-030, R-032). Each
    // descriptor is its own `internal static readonly` field so release
    // tracking can see one literal id per rule (RS2002); the analyzer
    // body and `SupportedDiagnostics` reference the fields directly.
    internal static readonly DiagnosticDescriptor ValueObjectNotSealedRecordRule =
        ArchitectureDescriptors.Error(
            "SYA0201",
            "A value object that is not a sealed record or a readonly record struct",
            "the value object '{0}' must be a sealed record or a readonly record struct. Fix: declare it as a sealed record or as a readonly record struct.",
            "A value object that can be subclassed, or that compares by reference, gives two equal values different identities, and a subclass can add state that equality ignores.");

    internal static readonly DiagnosticDescriptor ValueObjectMutableStateRule =
        ArchitectureDescriptors.Error(
            "SYA0202",
            "A value object with mutable state",
            "'{0}' is mutable state of the value object '{1}'. Fix: make the property get-only or init, or the field readonly, and build a new value instead of changing one.",
            "A value that changes after it is built breaks every collection and comparison that holds it, and the constructor's checks no longer guarantee anything.");

    internal static readonly DiagnosticDescriptor AggregateNonPrivateSetterRule =
        ArchitectureDescriptors.Error(
            "SYA0203",
            "An aggregate with a non-private setter or mutable field",
            "'{0}' lets callers change the aggregate '{1}'. Fix: make the setter private, or the field private or readonly, and change the state through a method of the aggregate.",
            "Any caller can change the aggregate's state without the aggregate's own method, so the rules that method checks can be broken.");

    internal static readonly DiagnosticDescriptor AggregateMutableCollectionRule =
        ArchitectureDescriptors.Error(
            "SYA0204",
            "An aggregate that exposes a mutable collection",
            "'{0}' exposes the mutable collection type '{2}' of the aggregate '{1}'. Fix: keep the collection in a private field, expose a read-only interface over it, and change it through a method of the aggregate.",
            "A caller can add or remove parts through the exposed collection and bypass the aggregate's rules, for example a line added without updating the total.");

    internal static readonly DiagnosticDescriptor StaleShapeDebtRule =
        ArchitectureDescriptors.Error(
            "SYA0205",
            "A shape debt entry that is stale",
            "the shape debt of '{0}' for {1} in architecture.yaml is stale: {2}. Fix: remove the entry from architecture.yaml.",
            "A debt entry for a symbol that now conforms, or is gone, still exempts it, so the violation could come back unnoticed.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics
    {
        get
        {
            return
                [
                    ValueObjectNotSealedRecordRule,
                    ValueObjectMutableStateRule,
                    AggregateNonPrivateSetterRule,
                    AggregateMutableCollectionRule,
                    StaleShapeDebtRule,
                ];
        }
    }

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        ArchitectureAnalysis.RegisterGated(context, static (startContext, manifest) =>
        {
            bool anyShapes = ShapeLayers.AnyLayerHasShapes(manifest);
            ShapeContext shapeContext = new(manifest);
            if (!anyShapes && !shapeContext.UnusedDebtEntries(startContext.Compilation.AssemblyName).Any())
            {
                return;
            }

            FindingsBag findings = new();
            SourceText manifestText = ArchitectureAnalysis.ManifestTextOf(
                startContext.Options.AdditionalFiles, manifest.Path, startContext.CancellationToken);

            if (anyShapes)
            {
                startContext.RegisterSymbolAction(
                    symbolContext => CollectType(symbolContext, shapeContext, findings),
                    SymbolKind.NamedType);
            }

            startContext.RegisterCompilationEndAction(endContext =>
                ReportAll(endContext, shapeContext, findings, manifestText));
        });
    }

    private static void CollectType(
        SymbolAnalysisContext context,
        ShapeContext shapeContext,
        FindingsBag findings)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        if (context.Symbol is not INamedTypeSymbol type)
        {
            return;
        }

        if (!shapeContext.TryGetShapes(type, out ShapeSet shapes))
        {
            return;
        }

        ApplyShapeChecks(type, shapes, findings);
    }

    // SYA0201..SYA0204 fire independently per marker: a type with both
    // `value-object` and `aggregate` shapes gets both sets of checks.
    private static void ApplyShapeChecks(INamedTypeSymbol type, ShapeSet shapes, FindingsBag findings)
    {
        if (shapes.HasValueObject)
        {
            CheckValueObject(type, findings);
        }

        if (!shapes.HasAggregate)
        {
            return;
        }

        CheckAggregate(type, findings);
    }

    private static void CheckValueObject(INamedTypeSymbol type, FindingsBag findings)
    {
        CheckValueObjectType(type, findings);
        CheckValueObjectMembers(type, findings);
    }

    // SYA0201: a value object must be a sealed record (reference) or a
    // readonly record struct (value).
    private static void CheckValueObjectType(INamedTypeSymbol type, FindingsBag findings)
    {
        bool isRecord = type.IsRecord;
        bool isReferenceType = type.IsReferenceType;
        bool isValueType = type.IsValueType;
        bool ok = isRecord && ((isReferenceType && type.IsSealed) || (isValueType && type.IsReadOnly));
        if (ok)
        {
            return;
        }

        findings.Add(new ShapeFinding(
            ValueObjectNotSealedRecordRule,
            type,
            [type.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)]));
    }

    // SYA0202: an instance property of a value object with a non-init
    // `set`, or an instance field that is not readonly. Roslyn reports
    // `IsStatic` for `const` fields, so the const short-circuit lives
    // in the `!field.IsStatic` guard above.
    private static void CheckValueObjectMembers(INamedTypeSymbol type, FindingsBag findings)
    {
        foreach (ISymbol member in type.GetMembers())
        {
            if (member.IsImplicitlyDeclared)
            {
                continue;
            }

            if (member is IPropertySymbol property && !property.IsStatic)
            {
                IMethodSymbol? setter = property.SetMethod;
                if (setter is { IsInitOnly: false })
                {
                    findings.Add(new ShapeFinding(
                        ValueObjectMutableStateRule,
                        member,
                        [
                            member.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
                            type.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
                        ]));
                }

                continue;
            }

            if (member is IFieldSymbol field && !field.IsStatic && !field.IsReadOnly)
            {
                findings.Add(new ShapeFinding(
                    ValueObjectMutableStateRule,
                    member,
                    [
                        member.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
                        type.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
                    ]));
            }
        }
    }

    // SYA0203: a non-private set/init on an instance property of an
    // aggregate, or a non-private non-readonly instance field. Roslyn
    // reports `IsStatic` for `const` fields, so the const short-circuit
    // lives in the `!field.IsStatic` guard inside `CheckAggregateField`.
    // SYA0204 runs in the same pass: a non-private property or field
    // (instance OR static) whose declared type is an array, or one of
    // the BCL mutable collection types in `MutableCollectionTypeNames`.
    private static void CheckAggregate(INamedTypeSymbol type, FindingsBag findings)
    {
        foreach (ISymbol member in type.GetMembers())
        {
            if (member.IsImplicitlyDeclared)
            {
                continue;
            }

            if (member is IPropertySymbol property)
            {
                CheckAggregateProperty(type, property, findings);
                continue;
            }

            if (member is IFieldSymbol field)
            {
                CheckAggregateField(type, field, findings);
            }
        }
    }

    private static void CheckAggregateProperty(INamedTypeSymbol type, IPropertySymbol property, FindingsBag findings)
    {
        if (!property.IsStatic)
        {
            ReportNonPrivateSetter(type, property, property.SetMethod, findings);
        }

        if (property.DeclaredAccessibility is Accessibility.Private)
        {
            return;
        }

        ReportMutableCollection(type, property, property.Type, findings);
    }

    private static void CheckAggregateField(INamedTypeSymbol type, IFieldSymbol field, FindingsBag findings)
    {
        if (!field.IsStatic && field.DeclaredAccessibility is not Accessibility.Private && !field.IsReadOnly)
        {
            findings.Add(new ShapeFinding(
                AggregateNonPrivateSetterRule,
                field,
                [
                    field.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
                    type.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
                ]));
        }

        if (field.DeclaredAccessibility is Accessibility.Private)
        {
            return;
        }

        ReportMutableCollection(type, field, field.Type, findings);
    }

    private static void ReportNonPrivateSetter(INamedTypeSymbol type, ISymbol member, IMethodSymbol? setter, FindingsBag findings)
    {
        if (setter is not { DeclaredAccessibility: not Accessibility.Private })
        {
            return;
        }

        findings.Add(new ShapeFinding(
            AggregateNonPrivateSetterRule,
            member,
            [
                member.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
                type.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
            ]));
    }

    private static void ReportMutableCollection(INamedTypeSymbol type, ISymbol member, ITypeSymbol declared, FindingsBag findings)
    {
        if (!IsMutableCollection(declared))
        {
            return;
        }

        findings.Add(new ShapeFinding(
            AggregateMutableCollectionRule,
            member,
            [
                member.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
                type.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
                declared.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
            ]));
    }

    // Mutable collection types SYA0204 lists. The metadata name is
    // the bare generic arity form (`List`1`, `Dictionary`2`), and the
    // namespace display is the symbol-format namespace; the two are
    // joined with a single `.` so the lookup matches what
    // `OriginalDefinition` actually reports. Arrays are matched by
    // symbol kind (`IArrayTypeSymbol`); they are not in this set.
    private static readonly ImmutableHashSet<string> _mutableCollectionTypeNames = ImmutableHashSet.CreateRange(StringComparer.Ordinal,
        [
            "System.Collections.Generic.List`1",
            "System.Collections.Generic.IList`1",
            "System.Collections.Generic.ICollection`1",
            "System.Collections.Generic.ISet`1",
            "System.Collections.Generic.HashSet`1",
            "System.Collections.Generic.SortedSet`1",
            "System.Collections.Generic.Dictionary`2",
            "System.Collections.Generic.IDictionary`2",
            "System.Collections.Generic.SortedDictionary`2",
            "System.Collections.ObjectModel.Collection`1",
        ]);

    private static bool IsMutableCollection(ITypeSymbol declared)
    {
        if (declared is IArrayTypeSymbol)
        {
            return true;
        }

        if (declared is not INamedTypeSymbol named)
        {
            return false;
        }

        INamedTypeSymbol original = named.OriginalDefinition;
        INamespaceSymbol? ns = original.ContainingNamespace;
        string? prefix = ns is { IsGlobalNamespace: false } ? ns.ToDisplayString() : null;
        string key = prefix is null ? original.MetadataName : prefix + "." + original.MetadataName;
        return _mutableCollectionTypeNames.Contains(key);
    }

    // The compilation-end action: report every collected finding
    // except those a same-project shape_debt entry silences, then
    // report SYA0205 for every entry that silenced no finding.
    private static void ReportAll(
        CompilationAnalysisContext context,
        ShapeContext shapeContext,
        FindingsBag findings,
        SourceText manifestText)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        List<ShapeFinding> reportable = [];

        foreach (ShapeFinding finding in findings.Snapshot())
        {
            string? id = finding.Symbol.GetDocumentationCommentId();
            if (id is null)
            {
                reportable.Add(finding);
                continue;
            }

            if (shapeContext.TryConsumeShapeDebt(context.Compilation.AssemblyName, id, finding.Rule.Id))
            {
                continue;
            }

            reportable.Add(finding);
        }

        foreach (ShapeFinding finding in reportable)
        {
            context.ReportDiagnostic(finding.ToDiagnostic());
        }

        foreach (ShapeDebtEntry entry in shapeContext.UnusedDebtEntries(context.Compilation.AssemblyName))
        {
            Location location = ArchitectureAnalysis.LocationOf(shapeContext.ManifestPath, manifestText, entry.Span);
            string symbolId = entry.Symbol;
            string reason = StaleReason(symbolId, context.Compilation);
            context.ReportDiagnostic(Diagnostic.Create(
                StaleShapeDebtRule,
                location,
                symbolId,
                entry.Rule,
                reason));
        }
    }

    private static string StaleReason(string symbolId, Compilation compilation)
    {
        ISymbol? resolved = DocumentationCommentId.GetFirstSymbolForDeclarationId(symbolId, compilation);
        return resolved is null ? StaleSymbolGoneNote : StaleNoLongerBreaksRuleNote;
    }

    private static string MakeDebtKey(string project, string ruleId, string symbolId)
        => project + "|" + ruleId + "|" + symbolId;

    // The shape matching and shape_debt bookkeeping (case 0005 step 4
    // D2, R-031, R-032). Layer matching goes through
    // `ShapeLayers.MatchingLayers` (the shared helper the analyzer
    // and the `pack --diff` advisory list both read), so a syntax
    // change in a layer's namespace pattern touches one method
    // instead of two.
    private sealed class ShapeContext
    {
        private readonly ArchitectureManifest _manifest;

        private readonly Dictionary<string, ShapeDebtEntry> _shapeDebtByKey = [with(StringComparer.Ordinal)];

        public ShapeContext(ArchitectureManifest manifest)
        {
            _manifest = manifest;
            foreach (ShapeDebtEntry entry in manifest.ShapeDebt)
            {
                _shapeDebtByKey[MakeDebtKey(entry.Project, entry.Rule, entry.Symbol)] = entry;
            }
        }

        public string ManifestPath => _manifest.Path;

        public bool TryGetShapes(INamedTypeSymbol type, out ShapeSet shapes)
        {
            string ns = type.ContainingNamespace is { IsGlobalNamespace: false } containing
                ? containing.ToDisplayString()
                : string.Empty;
            ShapeSet layerShapes = ShapeSet.None;
            foreach (ManifestLayer layer in ShapeLayers.MatchingLayers(_manifest, ns))
            {
                layerShapes = ShapeSet.Combine(layerShapes, ShapeSet.From(layer.Shapes));
            }

            bool isAggregate = layerShapes.HasAggregate && ShapeMarkers.IsAggregate(type);
            bool isValueObject = layerShapes.HasValueObject && ShapeMarkers.IsValueObject(type);
            shapes = new ShapeSet(isAggregate, isValueObject);
            return isAggregate || isValueObject;
        }

        public bool TryConsumeShapeDebt(string? project, string symbolId, string ruleId)
        {
            if (project is null)
            {
                return false;
            }

            string key = MakeDebtKey(project, ruleId, symbolId);
            if (!_shapeDebtByKey.ContainsKey(key))
            {
                return false;
            }

            _ = _shapeDebtByKey.Remove(key);
            return true;
        }

        public IEnumerable<ShapeDebtEntry> UnusedDebtEntries(string? project)
        {
            foreach (KeyValuePair<string, ShapeDebtEntry> kvp in _shapeDebtByKey)
            {
                if (!string.Equals(kvp.Value.Project, project, StringComparison.Ordinal))
                {
                    continue;
                }

                yield return kvp.Value;
            }
        }
    }

    private readonly struct ShapeSet
    {
        public ShapeSet(bool aggregate, bool valueObject)
        {
            HasAggregate = aggregate;
            HasValueObject = valueObject;
        }

        public bool HasAggregate { get; }

        public bool HasValueObject { get; }

        public static ShapeSet None => new(aggregate: false, valueObject: false);

        public static ShapeSet Combine(ShapeSet left, ShapeSet right)
            => new(aggregate: left.HasAggregate || right.HasAggregate, valueObject: left.HasValueObject || right.HasValueObject);

        public static ShapeSet From(ImmutableArray<string> shapes)
        {
            bool aggregate = false;
            bool valueObject = false;
            foreach (string shape in shapes)
            {
                if (string.Equals(shape, ShapeNames.Aggregate, StringComparison.Ordinal))
                {
                    aggregate = true;
                }
                else if (string.Equals(shape, ShapeNames.ValueObject, StringComparison.Ordinal))
                {
                    valueObject = true;
                }
            }

            return new ShapeSet(aggregate, valueObject);
        }
    }

    private sealed class FindingsBag
    {
        private readonly List<ShapeFinding> _findings = [];

        private readonly object _gate = new();

        public void Add(ShapeFinding finding)
        {
            lock (_gate)
            {
                _findings.Add(finding);
            }
        }

        public List<ShapeFinding> Snapshot()
        {
            lock (_gate)
            {
                return [.. _findings];
            }
        }
    }

    private sealed class ShapeFinding
    {
        public ShapeFinding(DiagnosticDescriptor rule, ISymbol symbol, string[] messageArgs)
        {
            Rule = rule;
            Symbol = symbol;
            MessageArgs = messageArgs;
        }

        public DiagnosticDescriptor Rule { get; }

        public ISymbol Symbol { get; }

        public string[] MessageArgs { get; }

        public Diagnostic ToDiagnostic()
        {
            Location location = FirstSourceLocation(Symbol) ?? Location.None;
            return Diagnostic.Create(Rule, location, MessageArgs);
        }
    }

    private static Location? FirstSourceLocation(ISymbol symbol)
    {
        foreach (Location candidate in symbol.Locations)
        {
            if (candidate.IsInSource)
            {
                return candidate;
            }
        }

        return null;
    }

    private const string StaleSymbolGoneNote = "the symbol no longer exists";

    private const string StaleNoLongerBreaksRuleNote = "the symbol no longer breaks this rule";
}