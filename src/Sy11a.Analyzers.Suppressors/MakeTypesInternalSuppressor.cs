using System;
using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Sy11a.Analyzers.Suppressors;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MakeTypesInternalSuppressor : PolicySuppressor<TypeDeclarationSyntax>
{
    private static readonly SuppressionDescriptor _rule = new(
        id: "SYS0001",
        suppressedDiagnosticId: "CA1515",
        justification: "xUnit requires collection definitions and fixtures to be public (xUnit1027); see Sy11a.Analyzers decision 0005");

    /// <summary>
    /// Creates the SYS0001 suppressor.
    /// </summary>
    public MakeTypesInternalSuppressor()
        : base(_rule)
    {
    }

    private protected override Func<SuppressionCandidate<TypeDeclarationSyntax>, bool>? CreateFilter(SuppressionAnalysisContext context)
    {
        XUnitTypes xunit = ResolveXunit(context.Compilation);
        if (!xunit.Any)
        {
            return null;
        }

        // Set of fixture types (type argument of one of the three fixture interfaces),
        // computed lazily on the first CA1515 that needs it.
        HashSet<INamedTypeSymbol>? fixtureTypes = null;

        return candidate => SuppressorDiagnostics.DeclaredClass(candidate, context.CancellationToken) is { } symbol
            && (SuppressorDiagnostics.HasAttribute(symbol, xunit.CollectionDefinition)
                || (fixtureTypes ??= CollectFixtureTypes(context.Compilation, xunit)).Contains(symbol));
    }

    private static XUnitTypes ResolveXunit(Compilation compilation)
    {
        return new XUnitTypes(
            compilation.GetTypeByMetadataName("Xunit.CollectionDefinitionAttribute"),
            compilation.GetTypeByMetadataName("Xunit.IClassFixture`1"),
            compilation.GetTypeByMetadataName("Xunit.ICollectionFixture`1"),
            compilation.GetTypeByMetadataName("Xunit.AssemblyFixtureAttribute"),
            compilation.GetTypeByMetadataName("Xunit.AssemblyFixtureAttribute`1"));
    }

    private static HashSet<INamedTypeSymbol> CollectFixtureTypes(Compilation compilation, XUnitTypes xunit)
    {
        HashSet<INamedTypeSymbol> result = [with(SymbolEqualityComparer.Default)];
        foreach (INamedTypeSymbol type in EnumerateNamedTypes(compilation.Assembly.GlobalNamespace))
        {
            AccumulateFixtureTypes(type, xunit, result);
        }
        AccumulateAssemblyFixtureTypes(compilation.Assembly, xunit, result);
        return result;
    }

    private static void AccumulateFixtureTypes(INamedTypeSymbol type, XUnitTypes xunit, HashSet<INamedTypeSymbol> sink)
    {
        foreach (INamedTypeSymbol iface in type.AllInterfaces)
        {
            INamedTypeSymbol original = iface.OriginalDefinition;
            if (!SymbolEqualityComparer.Default.Equals(original, xunit.ClassFixture)
                && !SymbolEqualityComparer.Default.Equals(original, xunit.CollectionFixture))
            {
                continue;
            }
            if (iface.TypeArguments.Length is 1 && iface.TypeArguments[0] is INamedTypeSymbol arg)
            {
                _ = sink.Add(arg);
                _ = sink.Add(arg.OriginalDefinition);
            }
        }
    }

    private static void AccumulateAssemblyFixtureTypes(IAssemblySymbol assembly, XUnitTypes xunit, HashSet<INamedTypeSymbol> sink)
    {
        foreach (AttributeData attribute in assembly.GetAttributes())
        {
            INamedTypeSymbol? attributeClass = attribute.AttributeClass;
            if (attributeClass is null)
            {
                continue;
            }
            if (SymbolEqualityComparer.Default.Equals(attributeClass, xunit.AssemblyFixtureNonGeneric)
                && attribute.ConstructorArguments.Length >= 1
                && attribute.ConstructorArguments[0].Value is INamedTypeSymbol fromCtor)
            {
                _ = sink.Add(fromCtor);
                _ = sink.Add(fromCtor.OriginalDefinition);
                continue;
            }
            if (SymbolEqualityComparer.Default.Equals(attributeClass.OriginalDefinition, xunit.AssemblyFixtureGeneric)
                && attributeClass.TypeArguments.Length >= 1
                && attributeClass.TypeArguments[0] is INamedTypeSymbol fromTypeArg)
            {
                _ = sink.Add(fromTypeArg);
                _ = sink.Add(fromTypeArg.OriginalDefinition);
            }
        }
    }

    private static IEnumerable<INamedTypeSymbol> EnumerateNamedTypes(INamespaceOrTypeSymbol symbol)
    {
        foreach (ISymbol member in symbol.GetMembers())
        {
            switch (member)
            {
                case INamespaceSymbol ns:
                    {
                        foreach (INamedTypeSymbol nested in EnumerateNamedTypes(ns))
                        {
                            yield return nested;
                        }
                        break;
                    }
                case INamedTypeSymbol type:
                    {
                        yield return type;
                        foreach (INamedTypeSymbol nested in EnumerateNestedTypes(type))
                        {
                            yield return nested;
                        }
                        break;
                    }
            }
        }
    }

    private static IEnumerable<INamedTypeSymbol> EnumerateNestedTypes(INamedTypeSymbol type)
    {
        foreach (INamedTypeSymbol nested in type.GetTypeMembers())
        {
            yield return nested;
            foreach (INamedTypeSymbol deeper in EnumerateNestedTypes(nested))
            {
                yield return deeper;
            }
        }
    }

    private readonly struct XUnitTypes
    {
        public XUnitTypes(
            INamedTypeSymbol? collectionDefinition,
            INamedTypeSymbol? classFixture,
            INamedTypeSymbol? collectionFixture,
            INamedTypeSymbol? assemblyFixtureNonGeneric,
            INamedTypeSymbol? assemblyFixtureGeneric)
        {
            CollectionDefinition = collectionDefinition;
            ClassFixture = classFixture;
            CollectionFixture = collectionFixture;
            AssemblyFixtureNonGeneric = assemblyFixtureNonGeneric;
            AssemblyFixtureGeneric = assemblyFixtureGeneric;
        }

        public INamedTypeSymbol? CollectionDefinition { get; }

        public INamedTypeSymbol? ClassFixture { get; }

        public INamedTypeSymbol? CollectionFixture { get; }

        public INamedTypeSymbol? AssemblyFixtureNonGeneric { get; }

        public INamedTypeSymbol? AssemblyFixtureGeneric { get; }

        public bool Any
        {
            get
            {
                return CollectionDefinition is not null
                    || ClassFixture is not null
                    || CollectionFixture is not null
                    || AssemblyFixtureNonGeneric is not null
                    || AssemblyFixtureGeneric is not null;
            }
        }
    }
}