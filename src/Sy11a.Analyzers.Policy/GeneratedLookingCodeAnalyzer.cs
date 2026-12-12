using System;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Sy11a.Metrics;

namespace Sy11a.Analyzers.Policy;

// SYG0001 (R-038, #121): the package's targets mark every compiled file of the
// repository's source tree `generated_code = false`, except files named like EF Core
// migrations, which keep `generated_code = true` so the third-party analyzers keep
// treating them as generated output. A migration-named file is the one place code
// can still escape the gate, so this analyzer judges everything such a tree
// declares: every type declaration (nested ones too, including enums and
// delegates, which can never qualify) must be a class deriving transitively from
// EF Core's Migration and carrying MigrationAttribute, or deriving from
// ModelSnapshot and carrying DbContextAttribute, and every top-level statement is
// reported on its own, since a migration-named file with top-level statements may
// declare no type at all. A qualifying type may declare only the members EF Core
// generates: a migration only `override` methods named `Up` or `Down` (one
// MigrationBuilder parameter) or `BuildTargetModel` (one ModelBuilder parameter),
// a snapshot only `override BuildModel` (one ModelBuilder parameter); any other
// member is reported at the member itself, because a hand-written helper there
// would ride the generated_code=true exemption past every other analyzer. The
// method bodies are not judged: a hand-edited Up/Down body stays allowed (R-038).
// Nested type declarations inside a qualifying type need no member report of their
// own - the type check reports every one that does not itself qualify. The
// attributes count on any partial declaration, because EF puts [Migration] on the
// .Designer.cs half of the pair while the .cs half only derives from Migration.
// When the EF Core types are not in the compilation, nothing in a migration-named
// file can qualify and every type declaration in it is reported. A tree is judged
// only when its `generated_code` option is true (written by the package's targets
// file); the same file-name patterns as the targets decide which trees are in
// scope.
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class GeneratedLookingCodeAnalyzer : DiagnosticAnalyzer
{
    private const string HelpLink = "https://github.com/sy11a/sy11a_analyzers/blob/master/docs/cases/0001-sy11a-analyzers/spec.md";

    private const string GeneratedCodeKey = "generated_code";
    private const string GeneratedCodeTrueValue = "true";
    private const string MigrationTypeName = "Microsoft.EntityFrameworkCore.Migrations.Migration";
    private const string MigrationAttributeTypeName = "Microsoft.EntityFrameworkCore.Migrations.MigrationAttribute";
    private const string ModelSnapshotTypeName = "Microsoft.EntityFrameworkCore.Infrastructure.ModelSnapshot";
    private const string DbContextAttributeTypeName = "Microsoft.EntityFrameworkCore.Infrastructure.DbContextAttribute";
    private const string MigrationBuilderTypeName = "Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder";
    private const string ModelBuilderTypeName = "Microsoft.EntityFrameworkCore.ModelBuilder";

    private static readonly DiagnosticDescriptor _notMigrationRule = new(
        id: "SYG0001",
        title: "File named like an EF Core migration declares a type that is not a migration or snapshot",
        messageFormat: "File '{0}' is named like an EF Core migration and is treated as generated code, but '{1}' is not an EF Core migration or model snapshot. Fix: move the type into a file that is not named like a migration; only EF Core-generated migrations and model snapshots belong here (R-038).",
        category: "Sy11a.Policy",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A file named like an EF Core migration is treated as generated and no analyzer looks at it, so any other code placed in it escapes the gate.",
        helpLinkUri: HelpLink);

    private static readonly DiagnosticDescriptor _topLevelStatementRule = new(
        id: "SYG0001",
        title: "File named like an EF Core migration contains top-level statements",
        messageFormat: "File '{0}' is named like an EF Core migration and is treated as generated code, but contains a top-level statement. Fix: move the top-level statement into a file that is not named like a migration (R-038).",
        category: "Sy11a.Policy",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A file named like an EF Core migration is treated as generated and no analyzer looks at it, so any other code placed in it escapes the gate.",
        helpLinkUri: HelpLink);

    private static readonly DiagnosticDescriptor _disallowedMemberRule = new(
        id: "SYG0001",
        title: "File named like an EF Core migration declares a member that is not an EF Core-generated override",
        messageFormat: "File '{0}' is named like an EF Core migration and is treated as generated code, but '{1}' declares member '{2}'. Fix: keep only the EF Core-generated overrides (Up, Down and BuildTargetModel for a migration, BuildModel for a snapshot), or move the member into a file that is not named like a migration (R-038).",
        category: "Sy11a.Policy",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A file named like an EF Core migration is treated as generated and no analyzer looks at it, so any other code placed in it escapes the gate.",
        helpLinkUri: HelpLink);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics
        => [_notMigrationRule, _topLevelStatementRule, _disallowedMemberRule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(startContext =>
        {
            Compilation compilation = startContext.Compilation;
            EfCoreTypes efTypes = new(
                compilation.GetTypeByMetadataName(MigrationTypeName),
                compilation.GetTypeByMetadataName(MigrationAttributeTypeName),
                compilation.GetTypeByMetadataName(ModelSnapshotTypeName),
                compilation.GetTypeByMetadataName(DbContextAttributeTypeName),
                compilation.GetTypeByMetadataName(MigrationBuilderTypeName),
                compilation.GetTypeByMetadataName(ModelBuilderTypeName));
            startContext.RegisterSemanticModelAction(modelContext => AnalyzeSemanticModel(modelContext, efTypes));
        });
    }

    private static void AnalyzeSemanticModel(SemanticModelAnalysisContext context, EfCoreTypes efTypes)
    {
        SyntaxTree tree = context.SemanticModel.SyntaxTree;
        string fileName = Path.GetFileName(tree.FilePath);
        if (!EfMigrationFileName.IsMatch(fileName)
            || !IsGenerated(context.Options.AnalyzerConfigOptionsProvider.GetOptions(tree)))
        {
            return;
        }

        foreach (SyntaxNode node in tree.GetRoot(context.CancellationToken).DescendantNodes())
        {
            switch (node)
            {
                case BaseTypeDeclarationSyntax typeDeclaration:
                    {
                        AnalyzeTypeDeclaration(typeDeclaration, context, efTypes);
                        break;
                    }

                case DelegateDeclarationSyntax delegateDeclaration:
                    {
                        ReportNonMigration(
                            context.SemanticModel.GetDeclaredSymbol(delegateDeclaration, context.CancellationToken),
                            delegateDeclaration.Identifier,
                            tree.FilePath,
                            context,
                            efTypes);
                        break;
                    }

                case GlobalStatementSyntax globalStatement:
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            _topLevelStatementRule,
                            globalStatement.Statement.GetLocation(),
                            tree.FilePath));
                        break;
                    }
            }
        }
    }

    // An enum or a delegate is never a migration; a type only qualifies when it is
    // a migration or a model snapshot (below). The declaration is visited at its
    // identifier, nested ones included. A qualifying type may still only declare
    // what EF Core generates: every member that is a direct child of this type
    // declaration in this file's syntax must be one of the generated overrides. The
    // bodies are not judged (a hand-edited Up/Down body stays allowed, R-038), only
    // the member shape.
    private static void AnalyzeTypeDeclaration(BaseTypeDeclarationSyntax typeDeclaration,
        SemanticModelAnalysisContext context, EfCoreTypes efTypes)
    {
        if (context.SemanticModel.GetDeclaredSymbol(typeDeclaration, context.CancellationToken)
            is not INamedTypeSymbol declaredType)
        {
            return;
        }

        bool isMigration = DerivesWithAttribute(declaredType, efTypes.Migration, efTypes.MigrationAttribute);
        if (!isMigration && !DerivesWithAttribute(declaredType, efTypes.Snapshot, efTypes.DbContextAttribute))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                _notMigrationRule,
                typeDeclaration.Identifier.GetLocation(),
                context.SemanticModel.SyntaxTree.FilePath,
                declaredType.ToDisplayString()));
            return;
        }

        // A qualifying type derives from EF Core classes, so it is always a
        // class/record declaration with a Members list; the guard keeps the
        // compiler's nullability happy for every other shape.
        if (typeDeclaration is not TypeDeclarationSyntax typeWithMembers)
        {
            return;
        }

        foreach (MemberDeclarationSyntax member in typeWithMembers.Members)
        {
            // Nested type declarations are judged by the type walk itself: any one
            // that does not itself qualify is already reported at its identifier.
            if (member is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax)
            {
                continue;
            }

            if (IsGeneratedOverride(member, isMigration, efTypes, context.SemanticModel,
                    context.CancellationToken))
            {
                continue;
            }

            SyntaxToken nameToken = GetMemberNameToken(member);
            context.ReportDiagnostic(Diagnostic.Create(
                _disallowedMemberRule,
                nameToken.GetLocation(),
                context.SemanticModel.SyntaxTree.FilePath,
                declaredType.ToDisplayString(),
                nameToken.ValueText));
        }
    }

    private static void ReportNonMigration(ISymbol? symbol, SyntaxToken identifier, string filePath,
        SemanticModelAnalysisContext context, EfCoreTypes efTypes)
    {
        if (symbol is not INamedTypeSymbol typeSymbol
            || DerivesWithAttribute(typeSymbol, efTypes.Migration, efTypes.MigrationAttribute)
            || DerivesWithAttribute(typeSymbol, efTypes.Snapshot, efTypes.DbContextAttribute))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            _notMigrationRule,
            identifier.GetLocation(),
            filePath,
            typeSymbol.ToDisplayString()));
    }

    // The tree options carry `generated_code = true` exactly when the package's
    // generated editorconfig marked the file as an EF-migration-named one.
    private static bool IsGenerated(AnalyzerConfigOptions options)
    {
        return options.TryGetValue(GeneratedCodeKey, out string? value)
            && string.Equals(value, GeneratedCodeTrueValue, StringComparison.OrdinalIgnoreCase);
    }

    // The one qualifying test: the type derives from one of EF Core's two base
    // types (the migration or the model snapshot) and carries the attribute that
    // belongs to it (MigrationAttribute or DbContextAttribute). The pair decides
    // which one; a base type or an attribute the compilation does not have (EF
    // Core is not referenced) means nothing qualifies.
    private static bool DerivesWithAttribute(INamedTypeSymbol type, INamedTypeSymbol? baseType,
        INamedTypeSymbol? attributeType)
    {
        return baseType is not null
            && attributeType is not null
            && DerivesFrom(type, baseType)
            && CarriesAttribute(type, attributeType);
    }

    private static bool DerivesFrom(INamedTypeSymbol type, INamedTypeSymbol baseType)
    {
        for (INamedTypeSymbol? current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
            {
                return true;
            }
        }

        return false;
    }

    private static bool CarriesAttribute(INamedTypeSymbol type, INamedTypeSymbol attributeType)
    {
        foreach (AttributeData attribute in type.GetAttributes())
        {
            if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, attributeType))
            {
                return true;
            }
        }

        return false;
    }

    // The members EF Core generates, and nothing else. A migration's Designer half
    // declares `override partial void Up/Down(MigrationBuilder)` and, when a
    // BuildTargetModel exists, `override partial void BuildTargetModel(ModelBuilder)`;
    // the snapshot declares `override partial void BuildModel(ModelBuilder)`. The
    // exact parameter types are required (a derived type or any other signature is a
    // violation), the name decides which type is expected, and everything that is
    // not an override method fails.
    private static bool IsGeneratedOverride(MemberDeclarationSyntax member, bool isMigration,
        EfCoreTypes efTypes, SemanticModel semanticModel, CancellationToken cancellationToken)
    {
        if (member is not MethodDeclarationSyntax method
            || !method.Modifiers.Any(SyntaxKind.OverrideKeyword)
            || semanticModel.GetDeclaredSymbol(method, cancellationToken) is not IMethodSymbol methodSymbol
            || methodSymbol.Parameters.Length is not 1)
        {
            return false;
        }

        string name = method.Identifier.ValueText;
        ITypeSymbol parameterType = methodSymbol.Parameters[0].Type;
        if (isMigration)
        {
            return name switch
            {
                "Up" or "Down" => IsOfEfType(parameterType, efTypes.MigrationBuilder),
                "BuildTargetModel" => IsOfEfType(parameterType, efTypes.ModelBuilder),
                _ => false,
            };
        }

        return string.Equals(name, "BuildModel", StringComparison.Ordinal)
            && IsOfEfType(parameterType, efTypes.ModelBuilder);
    }

    private static bool IsOfEfType(ITypeSymbol type, INamedTypeSymbol? expected)
        => expected is not null && SymbolEqualityComparer.Default.Equals(type, expected);

    // The reported token is the member's identifier when the declaration has one
    // (methods, constructors, properties, events); declarations without an
    // identifier (fields, indexers, operators, conversions) are visited at their
    // first token.
    private static SyntaxToken GetMemberNameToken(MemberDeclarationSyntax member)
    {
        return member switch
        {
            MethodDeclarationSyntax method => method.Identifier,
            ConstructorDeclarationSyntax constructor => constructor.Identifier,
            DestructorDeclarationSyntax destructor => destructor.Identifier,
            PropertyDeclarationSyntax property => property.Identifier,
            EventDeclarationSyntax eventDeclaration => eventDeclaration.Identifier,
            _ => member.GetFirstToken(),
        };
    }

    // The six EF Core symbols the judgments need: the four a file must resolve to
    // qualify as migration output (any of them missing means EF Core is not
    // referenced and nothing qualifies) and the two parameter types of the
    // generated overrides.
    private sealed class EfCoreTypes
    {
        internal EfCoreTypes(INamedTypeSymbol? migration, INamedTypeSymbol? migrationAttribute,
            INamedTypeSymbol? snapshot, INamedTypeSymbol? dbContextAttribute,
            INamedTypeSymbol? migrationBuilder, INamedTypeSymbol? modelBuilder)
        {
            Migration = migration;
            MigrationAttribute = migrationAttribute;
            Snapshot = snapshot;
            DbContextAttribute = dbContextAttribute;
            MigrationBuilder = migrationBuilder;
            ModelBuilder = modelBuilder;
        }

        internal INamedTypeSymbol? Migration { get; }
        internal INamedTypeSymbol? MigrationAttribute { get; }
        internal INamedTypeSymbol? Snapshot { get; }
        internal INamedTypeSymbol? DbContextAttribute { get; }
        internal INamedTypeSymbol? MigrationBuilder { get; }
        internal INamedTypeSymbol? ModelBuilder { get; }
    }
}
