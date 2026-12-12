using System;
using System.Collections.Immutable;

namespace Sy11a.Analyzers.Architecture.Manifest;

// The shape names the analyzer recognises as valid (case 0005 step 4
// D1, R-031, R-030). The analyzer (netstandard2.0) cannot reach the
// pattern catalog that lives in `Sy11a.Arch`, so the two pattern
// entries' IDs that have shape rules (`aggregate` and `value-object`)
// are held here as constants and pinned by a test against
// `CatalogLoader` entries of kind `pattern` with a template. The
// refactoring names are kept in a second constant set because the
// parser must distinguish them: a refactoring name in a `shapes:`
// entry is a typo with a specific SYA0901 message
// (`'<x>' is a refactoring, not a pattern; shapes take only
// aggregate or value-object`), and a totally unknown name gets a
// different one.
public static class ShapeNames
{
    public const string Aggregate = "aggregate";

    public const string ValueObject = "value-object";

    public static readonly ImmutableArray<string> All =
    [
        Aggregate,
        ValueObject,
    ];

    public static readonly ImmutableHashSet<string> AllSet = ImmutableHashSet.CreateRange(StringComparer.Ordinal, All);

    public static readonly ImmutableHashSet<string> Refactorings = ImmutableHashSet.CreateRange(StringComparer.Ordinal,
        new[]
        {
            "extract-method",
            "extract-class",
            "consolidate-duplicate",
            "replace-inheritance-with-delegation",
        });
}