using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Sy11a.Analyzers.TestGate;

// SYT0007 (R-004): in a test project or test support, an if whose condition reads
// configuration (Environment.GetEnvironmentVariable, AppContext.TryGetSwitch or
// AppContext.GetData) and whose true branch writes a file (File.Write*, File.Copy/Move
// to the destination, a writing FileStream, new StreamWriter) to a path that the same
// method also reads to compare. That is the hand-written "update the golden on a
// switch" shape: a failing test turns green by accepting whatever the code now
// produces, so the test must assert explicit expectations instead. Writes whose path
// local is assigned from Path.GetTempPath(), Path.GetTempFileName() or
// Directory.CreateTempSubdirectory() are arrangement and do not count.
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class HandWrittenSnapshotAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor _snapshotRule = TestGateRule.Create(
        id: "SYT0007",
        title: "Test overwrites a stored file behind a configuration switch",
        messageFormat: "This branch overwrites '{0}', which the same method also reads to compare. Fix: assert the stored file's content explicitly instead of updating it by switch (R-004).",
        description: "A switch that overwrites the expected file turns a failing test green by accepting whatever the code now produces; nobody reviews what changed.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [_snapshotRule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        TestScope.RegisterCompilationStartAction(context, static startContext =>
        {
            startContext.RegisterOperationAction(
                static operationContext => AnalyzeMethodBody(operationContext),
                OperationKind.MethodBodyOperation,
                OperationKind.ConstructorBodyOperation);
        });
    }

    private static void AnalyzeMethodBody(OperationAnalysisContext context)
    {
        IOperation? body = context.Operation switch
        {
            IMethodBodyOperation methodBody => (IOperation?)methodBody.BlockBody ?? methodBody.ExpressionBody,
            IConstructorBodyOperation constructorBody => (IOperation?)constructorBody.BlockBody ?? constructorBody.ExpressionBody,
            _ => null,
        };

        if (body is null)
        {
            return;
        }

        KnownTypes types = new(context.Compilation);
        HashSet<ISymbol> comparedPaths = CollectComparedPaths(body, types);
        HashSet<ISymbol> tempLocals = CollectTempLocals(body, types);
        foreach (IOperation operation in body.DescendantsAndSelf())
        {
            if (operation is not IConditionalOperation conditional
                || !ReadsConfiguration(conditional.Condition, types))
            {
                continue;
            }

            ISymbol? overwrittenPath = FindWrittenPath(conditional.WhenTrue, types, tempLocals);
            if (overwrittenPath is null || !comparedPaths.Contains(overwrittenPath))
            {
                continue;
            }

            context.ReportDiagnostic(Diagnostic.Create(
                _snapshotRule, conditional.Syntax.GetLocation(), overwrittenPath.Name));
        }
    }

    private static bool ReadsConfiguration(IOperation condition, KnownTypes types)
    {
        foreach (IOperation operation in condition.DescendantsAndSelf())
        {
            if (operation is IInvocationOperation invocation
                && (Matches(invocation.TargetMethod, types.Environment, "GetEnvironmentVariable")
                    || Matches(invocation.TargetMethod, types.AppContext, "TryGetSwitch")
                    || Matches(invocation.TargetMethod, types.AppContext, "GetData")))
            {
                return true;
            }
        }

        return false;
    }

    private static ISymbol? FindWrittenPath(IOperation branch, KnownTypes types, HashSet<ISymbol> tempLocals)
    {
        foreach (IOperation operation in branch.DescendantsAndSelf())
        {
            ISymbol? path = operation switch
            {
                IInvocationOperation invocation => PathOfWriteCall(invocation, types),
                IObjectCreationOperation creation => PathOfWriteCreation(creation, types),
                _ => null,
            };

            if (path is not null && !tempLocals.Contains(path))
            {
                return path;
            }
        }

        return null;
    }

    private static ISymbol? PathOfWriteCall(IInvocationOperation invocation, KnownTypes types)
    {
        IMethodSymbol method = invocation.TargetMethod;
        bool isWrite = Matches(method, types.File, "WriteAllText")
            || Matches(method, types.File, "WriteAllTextAsync")
            || Matches(method, types.File, "WriteAllBytes")
            || Matches(method, types.File, "WriteAllBytesAsync")
            || Matches(method, types.File, "WriteAllLines")
            || Matches(method, types.File, "WriteAllLinesAsync")
            || Matches(method, types.File, "AppendAllText")
            || Matches(method, types.File, "AppendAllTextAsync");
        bool isCopyOrMove = Matches(method, types.File, "Copy")
            || Matches(method, types.File, "Move");
        if (!isWrite && !isCopyOrMove)
        {
            return null;
        }

        // Copy and Move take the destination second: a copy *from* a fixture is
        // arrangement, so only the second argument is the path being written.
        int pathArgumentIndex = isCopyOrMove ? 1 : 0;
        return pathArgumentIndex < invocation.Arguments.Length
            ? PathSymbolOf(invocation.Arguments[pathArgumentIndex].Value)
            : null;
    }

    private static ISymbol? PathOfWriteCreation(IObjectCreationOperation creation, KnownTypes types)
    {
        if (creation.Constructor is null || creation.Arguments.Length is 0)
        {
            return null;
        }

        INamedTypeSymbol containingType = creation.Constructor.ContainingType;
        if (!SymbolEqualityComparer.Default.Equals(containingType, types.StreamWriter)
            && !(SymbolEqualityComparer.Default.Equals(containingType, types.FileStream) && FileStreamWrites(creation, types)))
        {
            return null;
        }

        return PathSymbolOf(creation.Arguments[0].Value);
    }

    // FileMode: CreateNew=1, Create=2, Open=3, OpenOrCreate=4, Truncate=5, Append=6.
    // FileAccess: Read=1, Write=2, ReadWrite=3. A mode other than Open, or an explicit
    // Write/ReadWrite access, opens the file for writing.
    private static bool FileStreamWrites(IObjectCreationOperation creation, KnownTypes types)
    {
        int? mode = null;
        int? access = null;
        foreach (IArgumentOperation argument in creation.Arguments)
        {
            if (Unwrap(argument.Value) is IFieldReferenceOperation enumField
                && enumField.ConstantValue.Value is int enumValue)
            {
                if (SymbolEqualityComparer.Default.Equals(enumField.Type, types.FileMode))
                {
                    mode = enumValue;
                }
                else if (SymbolEqualityComparer.Default.Equals(enumField.Type, types.FileAccess))
                {
                    access = enumValue;
                }
            }
        }

        return mode is 1 or 2 or 4 or 5 or 6 || access is 2 or 3;
    }

    private static HashSet<ISymbol> CollectComparedPaths(IOperation body, KnownTypes types)
    {
        HashSet<ISymbol> paths = [with(SymbolEqualityComparer.Default)];
        foreach (IOperation operation in body.DescendantsAndSelf())
        {
            ISymbol? path = operation switch
            {
                IInvocationOperation invocation when ReadsPath(invocation, types) =>
                    PathSymbolOf(invocation.Arguments[0].Value),
                IObjectCreationOperation creation
                    when creation.Constructor is not null
                        && creation.Arguments.Length > 0
                        && SymbolEqualityComparer.Default.Equals(creation.Constructor.ContainingType, types.StreamReader) =>
                    PathSymbolOf(creation.Arguments[0].Value),
                _ => null,
            };

            if (path is not null)
            {
                _ = paths.Add(path);
            }
        }

        return paths;
    }

    private static bool ReadsPath(IInvocationOperation invocation, KnownTypes types)
    {
        IMethodSymbol method = invocation.TargetMethod;
        return invocation.Arguments.Length > 0
            && (Matches(method, types.File, "ReadAllText")
                || Matches(method, types.File, "ReadAllTextAsync")
                || Matches(method, types.File, "ReadAllBytes")
                || Matches(method, types.File, "ReadAllBytesAsync")
                || Matches(method, types.File, "ReadAllLines")
                || Matches(method, types.File, "ReadAllLinesAsync")
                || Matches(method, types.File, "Exists")
                || Matches(method, types.File, "OpenRead"));
    }

    private static HashSet<ISymbol> CollectTempLocals(IOperation body, KnownTypes types)
    {
        HashSet<ISymbol> locals = [with(SymbolEqualityComparer.Default)];
        foreach (IOperation operation in body.DescendantsAndSelf())
        {
            if (operation is IVariableDeclaratorOperation declarator
                && declarator.Initializer is not null
                && ComesFromTempSource(declarator.Initializer.Value, types))
            {
                _ = locals.Add(declarator.Symbol);
            }
            else if (operation is ISimpleAssignmentOperation assignment
                && PathSymbolOf(assignment.Target) is { } target
                && ComesFromTempSource(assignment.Value, types))
            {
                _ = locals.Add(target);
            }
        }

        return locals;
    }

    // One step only: the value is the temp call itself, or an access whose instance or
    // arguments carry the call directly (CreateTempSubdirectory().FullName,
    // Path.Combine(Path.GetTempPath(), name)). A local copied from another local is not
    // followed further.
    private static bool ComesFromTempSource(IOperation operation, KnownTypes types)
    {
        switch (Unwrap(operation))
        {
            case IInvocationOperation invocation:
                {
                    if (Matches(invocation.TargetMethod, types.Path, "GetTempPath")
                        || Matches(invocation.TargetMethod, types.Path, "GetTempFileName")
                        || Matches(invocation.TargetMethod, types.Directory, "CreateTempSubdirectory"))
                    {
                        return true;
                    }

                    return HasTempSourceArgument(invocation.Arguments, types);
                }

            case IPropertyReferenceOperation property:
                {
                    return property.Instance is not null && ComesFromTempSource(property.Instance, types);
                }

            case IObjectCreationOperation creation:
                {
                    return HasTempSourceArgument(creation.Arguments, types);
                }

            default:
                return false;
        }
    }

    private static bool HasTempSourceArgument(ImmutableArray<IArgumentOperation> arguments, KnownTypes types)
    {
        foreach (IArgumentOperation argument in arguments)
        {
            if (ComesFromTempSource(argument.Value, types))
            {
                return true;
            }
        }

        return false;
    }

    private static ISymbol? PathSymbolOf(IOperation value)
    {
        return Unwrap(value) switch
        {
            ILocalReferenceOperation local => local.Local,
            IParameterReferenceOperation parameter => parameter.Parameter,
            IFieldReferenceOperation field => field.Field,
            _ => null,
        };
    }

    private static IOperation Unwrap(IOperation operation)
    {
        IOperation current = operation;
        while (current is IConversionOperation or IParenthesizedOperation)
        {
            current = current switch
            {
                IConversionOperation converted => converted.Operand,
                IParenthesizedOperation wrapped => wrapped.Operand,
                _ => current,
            };
        }

        return current;
    }

    // A method of `containingType` named `name`, or any of its members when `name` is null.
    private static bool Matches(IMethodSymbol method, INamedTypeSymbol? containingType, string? name)
    {
        return containingType is not null
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, containingType)
            && (name is null || string.Equals(method.Name, name, StringComparison.Ordinal));
    }

    private sealed class KnownTypes
    {
        public KnownTypes(Compilation compilation)
        {
            File = compilation.GetTypeByMetadataName("System.IO.File");
            Environment = compilation.GetTypeByMetadataName("System.Environment");
            AppContext = compilation.GetTypeByMetadataName("System.AppContext");
            Directory = compilation.GetTypeByMetadataName("System.IO.Directory");
            Path = compilation.GetTypeByMetadataName("System.IO.Path");
            FileStream = compilation.GetTypeByMetadataName("System.IO.FileStream");
            StreamWriter = compilation.GetTypeByMetadataName("System.IO.StreamWriter");
            StreamReader = compilation.GetTypeByMetadataName("System.IO.StreamReader");
            FileMode = compilation.GetTypeByMetadataName("System.IO.FileMode");
            FileAccess = compilation.GetTypeByMetadataName("System.IO.FileAccess");
        }

        public INamedTypeSymbol? File { get; }
        public INamedTypeSymbol? Environment { get; }
        public INamedTypeSymbol? AppContext { get; }
        public INamedTypeSymbol? Directory { get; }
        public INamedTypeSymbol? Path { get; }
        public INamedTypeSymbol? FileStream { get; }
        public INamedTypeSymbol? StreamWriter { get; }
        public INamedTypeSymbol? StreamReader { get; }
        public INamedTypeSymbol? FileMode { get; }
        public INamedTypeSymbol? FileAccess { get; }
    }
}
