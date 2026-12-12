using System;
using Microsoft.CodeAnalysis;

namespace Sy11a.Analyzers.Architecture;

// Marker interface detection for the shape rules SYA0201..SYA0204
// (case 0005 step 4 D2). A type gets the `aggregate` shape when its
// own declared base list names `IAggregateRoot` by simple name, in
// any namespace; it gets `value-object` for `IValueObject`. The
// shared check here is what `Sy11a.Arch` reuses for the
// `pack --diff` Advisory section's "unmarked in shaped layer"
// group (step 4 D3); the analyzer (netstandard2.0) and the tool
// (`Sy11a.Arch`) read the same constants, so a marker rename or
// removal only changes one place.
public static class ShapeMarkers
{
    public const string AggregateMarkerName = "IAggregateRoot";

    public const string ValueObjectMarkerName = "IValueObject";

    public static bool IsAggregate(INamedTypeSymbol type)
        => HasMarkerInterface(type, AggregateMarkerName);

    public static bool IsValueObject(INamedTypeSymbol type)
        => HasMarkerInterface(type, ValueObjectMarkerName);

    public static bool IsMarked(INamedTypeSymbol type)
        => IsAggregate(type) || IsValueObject(type);

    private static bool HasMarkerInterface(INamedTypeSymbol type, string markerName)
    {
        foreach (INamedTypeSymbol iface in type.Interfaces)
        {
            if (string.Equals(iface.Name, markerName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}