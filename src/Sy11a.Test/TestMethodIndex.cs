using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sy11a.Test;

// The xUnit test methods of one C# source, parsed with syntax only (no
// compilation). A test method is one with a [Fact] or [Theory] attribute, with
// or without a namespace qualifier (Xunit.Fact) and with or without arguments
// ([Fact(Skip = "...")]); both the bare and the Attribute-suffixed name count.
internal sealed class TestMethodIndex
{
    private TestMethodIndex(IReadOnlyDictionary<string, TestMethodDeclaration> methods) => Methods = methods;

    public IReadOnlyDictionary<string, TestMethodDeclaration> Methods { get; }

    public static TestMethodIndex Parse(string sourceText, CancellationToken ct)
    {
        SyntaxTree tree = CSharpSyntaxTree.ParseText(sourceText, cancellationToken: ct);
        CompilationUnitSyntax root = (CompilationUnitSyntax)tree.GetRoot(ct);
        Dictionary<string, TestMethodDeclaration> methods = [with(StringComparer.Ordinal)];

        foreach (MethodDeclarationSyntax method in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            if (!HasTestAttribute(method))
            {
                continue;
            }

            string key = KeyOf(method);
            if (!methods.ContainsKey(key))
            {
                FileLinePositionSpan span = method.GetLocation().GetLineSpan();
                int startLine = span.StartLinePosition.Line + 1;
                if (method.AttributeLists.Count > 0)
                {
                    startLine = method.AttributeLists[0].GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                }

                methods[key] = new TestMethodDeclaration(
                    key,
                    startLine,
                    span.EndLinePosition.Line + 1,
                    IsSkipped(method),
                    TestMethodShape.BodyHash(method),
                    TestMethodShape.PinsReason(method),
                    TestMethodShape.IsTheory(method),
                    TestMethodShape.InlineDataCount(method),
                    TestMethodShape.OnlyInlineData(method));
            }
        }

        return new TestMethodIndex(methods);
    }

    private static bool HasTestAttribute(MethodDeclarationSyntax method)
    {
        foreach (AttributeListSyntax list in method.AttributeLists)
        {
            foreach (AttributeSyntax attribute in list.Attributes)
            {
                if (IsTestAttributeName(SimpleNameOf(attribute.Name)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsTestAttributeName(string name)
    {
        string bare = name.EndsWith("Attribute", StringComparison.Ordinal) ? name[..^"Attribute".Length] : name;
        return bare is "Fact" or "Theory";
    }

    // A [Fact]/[Theory] attribute turns the test off with a named argument
    // Skip, SkipUnless or SkipWhen (xUnit v3); any of the three counts.
    private static bool IsSkipped(MethodDeclarationSyntax method)
    {
        foreach (AttributeListSyntax list in method.AttributeLists)
        {
            foreach (AttributeSyntax attribute in list.Attributes)
            {
                if (!IsTestAttributeName(SimpleNameOf(attribute.Name))
                    || attribute.ArgumentList is null)
                {
                    continue;
                }

                foreach (AttributeArgumentSyntax argument in attribute.ArgumentList.Arguments)
                {
                    if (argument.NameEquals?.Name.Identifier.ValueText is "Skip" or "SkipUnless" or "SkipWhen")
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    // The last identifier of any name form: "Fact", "Xunit.Fact",
    // "global::Xunit.Fact", "Fact<...>".
    private static string SimpleNameOf(NameSyntax name)
    {
        string text = name.ToString();
        int generic = text.IndexOf('<', StringComparison.Ordinal);
        if (generic >= 0)
        {
            text = text[..generic];
        }

        int lastSeparator = text.LastIndexOfAny(['.', ':']);
        return lastSeparator >= 0 ? text[(lastSeparator + 1)..] : text;
    }

    private static string KeyOf(MethodDeclarationSyntax method)
    {
        List<string> typeParts = [];
        List<string> namespaceParts = [];
        for (SyntaxNode? node = method.Parent; node is not null; node = node.Parent)
        {
            if (node is TypeDeclarationSyntax type)
            {
                // The identifier text without type parameters, outermost first.
                typeParts.Insert(0, type.Identifier.ValueText);
            }
            else if (node is BaseNamespaceDeclarationSyntax namespaceDeclaration)
            {
                // Walking up finds inner namespaces first; each outer one is
                // prepended, so a nested namespace block joins with '.'.
                namespaceParts.Insert(0, namespaceDeclaration.Name.ToString());
            }
        }

        string classPath = string.Join('+', typeParts);
        string fullName = namespaceParts.Count is 0 ? classPath : string.Join('.', namespaceParts) + "." + classPath;
        return $"{fullName}.{method.Identifier.ValueText}";
    }
}
