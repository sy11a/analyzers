using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sy11a.Templates.SmallTests;

/// <summary>
/// The C# sources of the five templates (0005 R-041, R-042): each parses, sits in the file-scoped namespace placeholder, and declares one
/// top-level type named like its file (MA0048); the marker interfaces of <c>sy11a-module</c> are <c>internal</c> (CA1040).
/// </summary>
public sealed class TemplateSourceTests
{
    public static TheoryData<string> SourceFiles { get; } =
        [.. TemplateTree.Names.SelectMany(template => TemplateTree.SourceFiles(template)).Select(file => Path.GetRelativePath(TemplateTree.ContentDirectory, file))];

    private static readonly string[] _markerNames = ["IAggregateRoot", "IValueObject"];

    public static TheoryData<string> Markers { get; } = [.. _markerNames];

    [Fact]
    public void EveryTemplateHasAtLeastOneSourceFile()
        => Assert.All(TemplateTree.Names, template => Assert.NotEmpty(TemplateTree.SourceFiles(template)));

    [Theory]
    [MemberData(nameof(SourceFiles))]
    public void TheFileParsesWithNoError(string relativePath)
    {
        CompilationUnitSyntax root = Parse(relativePath, out SyntaxTree tree);

        Assert.DoesNotContain(tree.GetDiagnostics(TestContext.Current.CancellationToken), d => d.Severity is DiagnosticSeverity.Error);
        Assert.NotNull(root);
    }

    [Theory]
    [MemberData(nameof(SourceFiles))]
    public void TheFileUsesTheFileScopedNamespacePlaceholder(string relativePath)
    {
        CompilationUnitSyntax root = Parse(relativePath, out _);

        BaseNamespaceDeclarationSyntax declaration = Assert.Single(root.Members.OfType<BaseNamespaceDeclarationSyntax>());
        _ = Assert.IsType<FileScopedNamespaceDeclarationSyntax>(declaration);
        Assert.Equal(TemplateTree.Namespace, declaration.Name.ToString());
    }

    [Theory]
    [MemberData(nameof(SourceFiles))]
    public void TheFileDeclaresOneTopLevelTypeNamedLikeTheFile(string relativePath)
    {
        CompilationUnitSyntax root = Parse(relativePath, out _);

        Assert.DoesNotContain(root.Members, member => member is not BaseNamespaceDeclarationSyntax);
        MemberDeclarationSyntax[] members = [.. root.Members.OfType<BaseNamespaceDeclarationSyntax>().SelectMany(n => n.Members)];
        MemberDeclarationSyntax member = Assert.Single(members);
        BaseTypeDeclarationSyntax type = Assert.IsType<BaseTypeDeclarationSyntax>(member, exactMatch: false);
        Assert.Equal(Path.GetFileNameWithoutExtension(relativePath), type.Identifier.ValueText);
    }

    [Theory]
    [MemberData(nameof(Markers))]
    public void TheMarkerInterfaceIsAnInternalEmptyInterfaceInTheModuleTemplate(string marker)
    {
        CompilationUnitSyntax root = Parse(Path.Combine("sy11a-module", marker + ".cs"), out _);

        InterfaceDeclarationSyntax declaration = Assert.Single(root.DescendantNodes().OfType<InterfaceDeclarationSyntax>());
        Assert.Equal(marker, declaration.Identifier.ValueText);
        Assert.Contains(declaration.Modifiers, modifier => modifier.IsKind(SyntaxKind.InternalKeyword));
        Assert.DoesNotContain(declaration.Modifiers, modifier => modifier.IsKind(SyntaxKind.PublicKeyword));
        Assert.Empty(declaration.Members);
        // A semicolon declaration, no braces (MA0206).
        Assert.True(declaration.OpenBraceToken.IsKind(SyntaxKind.None), marker + " is declared with braces");
        Assert.True(declaration.SemicolonToken.IsKind(SyntaxKind.SemicolonToken), marker + " does not end in a semicolon");
    }

    // The handlers are static classes with a static HandleAsync (CA1822) that uses its token first (RCS1163).
    [Theory]
    [InlineData("sy11a-command", "Sy11aCommandNameHandler")]
    [InlineData("sy11a-query", "Sy11aQueryNameHandler")]
    public void TheHandlerIsStaticAndChecksTheTokenFirst(string template, string handler)
    {
        CompilationUnitSyntax root = Parse(Path.Combine(template, handler + ".cs"), out _);

        ClassDeclarationSyntax type = Assert.Single(root.DescendantNodes().OfType<ClassDeclarationSyntax>());
        Assert.Contains(type.Modifiers, modifier => modifier.IsKind(SyntaxKind.StaticKeyword));
        MethodDeclarationSyntax method = Assert.Single(type.Members.OfType<MethodDeclarationSyntax>(), m => m.Identifier.ValueText is "HandleAsync");
        Assert.Contains(method.Modifiers, modifier => modifier.IsKind(SyntaxKind.StaticKeyword));
        Assert.NotNull(method.Body);
        Assert.Equal("cancellationToken.ThrowIfCancellationRequested();", method.Body.Statements.FirstOrDefault()?.ToString());
    }

    [Fact]
    public void TheModuleTemplateEmitsExactlyTheTwoMarkers()
    {
        string[] files = [.. TemplateTree.SourceFiles("sy11a-module").Select(file => Path.GetFileNameWithoutExtension(file)).OfType<string>()];

        Assert.Equal<string>(_markerNames, files.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("sy11a-value-object", "Sy11aValueObjectName", "IValueObject")]
    [InlineData("sy11a-aggregate", "Sy11aAggregateName", "IAggregateRoot")]
    public void TheShapeTemplateNamesItsMarkerInItsOwnBaseList(string template, string typeName, string marker)
    {
        CompilationUnitSyntax root = Parse(Path.Combine(template, typeName + ".cs"), out _);

        TypeDeclarationSyntax type = Assert.Single(root.DescendantNodes().OfType<TypeDeclarationSyntax>(), t => t.Identifier.ValueText == typeName);
        Assert.NotNull(type.BaseList);
        Assert.Contains(type.BaseList.Types, baseType => baseType.Type.ToString() == marker);
        Assert.Contains(type.Modifiers, modifier => modifier.IsKind(SyntaxKind.SealedKeyword));
    }

    private static CompilationUnitSyntax Parse(string relativePath, out SyntaxTree tree)
    {
        string path = Path.Combine(TemplateTree.ContentDirectory, relativePath);
        tree = CSharpSyntaxTree.ParseText(File.ReadAllText(path), path: path, cancellationToken: TestContext.Current.CancellationToken);
        return tree.GetCompilationUnitRoot(TestContext.Current.CancellationToken);
    }
}
