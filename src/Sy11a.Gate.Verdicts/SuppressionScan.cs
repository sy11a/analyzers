using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Sy11a.Gate.Verdicts;

// The R-083 suppression scan internals (case 0006 step 7 T3): one tree's
// scan for `#pragma warning disable <ids>` directives and
// `[SuppressMessage]` / `[UnconditionalSuppressMessage]` attributes.
// Lives in its own type so `VerdictCompilations` stays under the
// SYA0103 coupling limit (every Roslyn syntax/symbol type it uses
// would otherwise push the host class over the threshold); the public
// surface (`VerdictCompilations.ScanSuppressions`) is unchanged.
internal static class SuppressionScan
{
    // Walk one tree and append every suppression site to `sites`.
    // A `#pragma warning disable` directive becomes one site per ID
    // it names (the directive's span); a SuppressMessage attribute
    // becomes one site with the `checkId` read as a compile-time
    // constant string and trimmed of any `:` message tail, or null
    // when the `checkId` is not a constant (fail closed).
    //
    // Walks the directive trivia of the whole tree, so a directive
    // in a disabled `#if` branch is included too (case 0006 step 7 T3
    // point 1). `#nullable` lives on `NullableDirectiveTrivia`, not
    // `PragmaWarningDirectiveTrivia`, so it never reaches the pragma
    // branch below; a `#pragma warning restore` is on
    // `RestoreKeyword` and is filtered out by the `DisableKeyword`
    // check; a bare disable with no IDs is already SY-PRAGMA at the
    // directive and is filtered out by the `ErrorCodes.Count == 0`
    // check.
    public static void Collect(SyntaxTree tree, Compilation compilation, string repoRel, List<SuppressionSite> sites)
    {
        SyntaxNode root = tree.GetRoot(CancellationToken.None);
        SourceText text = tree.GetText(CancellationToken.None);

        foreach (SyntaxTrivia trivia in root.DescendantTrivia(descendIntoTrivia: true))
        {
            if (!trivia.IsKind(SyntaxKind.PragmaWarningDirectiveTrivia))
            {
                continue;
            }

            SyntaxNode? structure = trivia.GetStructure();
            if (structure is not PragmaWarningDirectiveTriviaSyntax directive)
            {
                continue;
            }

            AddPragmaSites(directive, text, repoRel, sites);
        }

        SemanticModel model = compilation.GetSemanticModel(tree);
        foreach (AttributeSyntax attribute in root.DescendantNodes().OfType<AttributeSyntax>())
        {
            AddAttributeSite(attribute, model, text, repoRel, sites);
        }
    }

    // Add one SuppressionSite per ID the `#pragma warning disable`
    // directive names. Skip `restore` and a bare disable (no IDs) -
    // the bare form is already SY-PRAGMA. The site span is the
    // directive's span, the rule ID is read the way the C# compiler
    // reads it (see `ReadPragmaId` below): a bare numeric literal is
    // the full diagnostic ID minus its `CS` prefix and zero-padded
    // (compiler maps `#pragma warning disable 168` to `CS0168`), an
    // `IdentifierNameSyntax` is taken as the verbatim identifier text
    // (`CA2000`, `SYT0001`, ...), and any other shape (a string
    // literal, a cast, a parenthesised expression - the C# spec only
    // allows a decimal-digit run or a full error code here, but the
    // Roslyn parser does not reject an arbitrary expression at the
    // syntax-tree level) is left as null so the report names the
    // ID-read failure (fail closed).
    private static void AddPragmaSites(PragmaWarningDirectiveTriviaSyntax directive, SourceText text, string repoRel, List<SuppressionSite> sites)
    {
        if (!directive.DisableOrRestoreKeyword.IsKind(SyntaxKind.DisableKeyword))
        {
            return;
        }

        SeparatedSyntaxList<ExpressionSyntax> ids = directive.ErrorCodes;
        if (ids.Count is 0)
        {
            return;
        }

        (int startLine, int startColumn, int endLine) = SpanAsLineColumn(text, directive.Span);
        foreach (ExpressionSyntax id in ids)
        {
            sites.Add(new SuppressionSite(repoRel, startLine, startColumn, endLine, ReadPragmaId(id), "pragma"));
        }
    }

    // Read one `#pragma warning disable <id>` argument as the compiler
    // reads it. An `IdentifierNameSyntax` keeps its `ValueText`
    // (syntactic identifier, `@`-prefix stripped: `@CA2000` -> `CA2000`,
    // escape sequences already resolved). A numeric `LiteralExpressionSyntax`
    // is the diagnostic ID's four-digit tail; the compiler prefixes it
    // with `CS` and zero-pads to width 4, so `168` becomes `CS0168`.
    // Any other expression shape (a string literal like `"CA2000"`,
    // a parenthesised expression, a unary/cast expression, ...) is
    // not a form the C# spec accepts in this position; returning null
    // here means the suppression site is reported with no rule ID
    // (fail closed), naming the ID-read failure rather than naming a
    // wrong rule. The previous code used `id.ToString()`, which for
    // `168` produced the bare token text - not the diagnostic ID the
    // compiler emits and not an ID the gate's catalog recognises -
    // so `168` was treated as ungated and the suppression passed
    // (fail open, the bug R-083 task describes).
    private static string? ReadPragmaId(ExpressionSyntax id)
    {
        return id switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            LiteralExpressionSyntax literal when literal.Token.Value is int n
                => $"CS{n.ToString("D4", CultureInfo.InvariantCulture)}",
            _ => null,
        };
    }

    // Add one SuppressionSite for the `[SuppressMessage]` /
    // `[UnconditionalSuppressMessage]` attribute. The site is added
    // when the attribute binds to one of those types in the semantic
    // model, or when its rightmost name matches one of those types and
    // the binding failed (the simple-name fallback is fail closed: an
    // unresolvable attribute of that name still counts). The bound
    // path uses the constructor's `IMethodSymbol` to resolve the
    // `checkId` argument by parameter name (named arguments, regardless
    // of position) or by positional index when no name is given; a
    // site is still emitted with `RuleId = null` when the recognized
    // attribute has no `checkId` argument at all (fail closed).
    //
    // Reading `Arguments[1]` (case 0006 step 7 T3 point 2 review 4)
    // would read the second positional argument regardless of
    // `NameColon`/`NameEquals`; a call site like
    // `[SuppressMessage(checkId: "CA2000", category: "X")]` placed
    // `checkId` at index 0 and `category` at index 1, so the old
    // code read "X" - not gated - and the suppression passed (fail
    // open). Binding to the constructor picks the parameter named
    // `checkId` whichever positional slot it sits in.
    private static void AddAttributeSite(AttributeSyntax attribute, SemanticModel model, SourceText text, string repoRel, List<SuppressionSite> sites)
    {
        string? simpleName = RightmostName(attribute.Name);
        bool matchesName = IsSuppressMessageSimpleName(simpleName);
        bool bound = false;
        bool isErrorType = false;
        IMethodSymbol? boundConstructor = null;
        ITypeSymbol? boundType = model.GetTypeInfo(attribute, CancellationToken.None).Type;
        if (boundType is INamedTypeSymbol nts && nts.TypeKind is not TypeKind.Error)
        {
            string fullName = nts.ToDisplayString();
            bound = fullName is "System.Diagnostics.CodeAnalysis.SuppressMessageAttribute"
                or "System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessageAttribute";
            if (bound)
            {
                boundConstructor = model.GetSymbolInfo(attribute, CancellationToken.None).Symbol as IMethodSymbol;
            }
        }
        else if (boundType is { TypeKind: TypeKind.Error })
        {
            isErrorType = true;
        }

        if (!bound && !(isErrorType && matchesName))
        {
            return;
        }

        AttributeArgumentListSyntax? argList = attribute.ArgumentList;
        AttributeArgumentSyntax? checkIdArg = argList is null
            ? null
            : ResolveCheckIdArgument(argList, boundConstructor);

        string? ruleId;
        if (checkIdArg is not null)
        {
            Optional<object?> constant = model.GetConstantValue(checkIdArg.Expression, CancellationToken.None);
            ruleId = ExtractCheckId(constant);
        }
        else
        {
            // Recognized attribute with no `checkId` argument at all:
            // fail closed - emit the site with a null RuleId so the
            // report names the ID-read failure rather than naming a
            // wrong rule.
            ruleId = null;
        }

        (int startLine, int startColumn, int endLine) = SpanAsLineColumn(text, attribute.Span);
        sites.Add(new SuppressionSite(repoRel, startLine, startColumn, endLine, ruleId, "attribute"));
    }

    // Pick the `AttributeArgumentSyntax` whose value is the `checkId`.
    // When the attribute bound to a known constructor, walk the
    // arguments in source order: a named argument whose `NameEquals`
    // or `NameColon` names a parameter the constructor declares
    // returns immediately when that parameter is `checkId`; a
    // positional argument is matched against the parameter at the
    // running positional index (only positional arguments advance the
    // index). When the attribute did not bind (the unbound simple-
    // name fallback) or the bound constructor does not declare a
    // `checkId` parameter, the second positional argument (the
    // existing pre-binding rule) is returned - this preserves the
    // `[System.Diagnostics.CodeAnalysis.SuppressMessage(...)]` unbound
    // case where there is no `IMethodSymbol` to walk.
    private static AttributeArgumentSyntax? ResolveCheckIdArgument(
        AttributeArgumentListSyntax argList,
        IMethodSymbol? boundConstructor)
    {
        if (boundConstructor?.Parameters.Any(static p => string.Equals(p.Name, "checkId", StringComparison.Ordinal)) is true)
        {
            int positionalIndex = 0;
            foreach (AttributeArgumentSyntax argument in argList.Arguments)
            {
                string? argumentName = GetArgumentName(argument);
                if (argumentName is not null)
                {
                    if (string.Equals(argumentName, "checkId", StringComparison.Ordinal))
                    {
                        return argument;
                    }

                    continue;
                }

                if (positionalIndex < boundConstructor.Parameters.Length
                    && string.Equals(boundConstructor.Parameters[positionalIndex].Name, "checkId", StringComparison.Ordinal))
                {
                    return argument;
                }

                positionalIndex++;
            }

            return null;
        }

        int seenPositional = 0;
        foreach (AttributeArgumentSyntax argument in argList.Arguments)
        {
            if (GetArgumentName(argument) is not null)
            {
                continue;
            }

            if (seenPositional is 1)
            {
                return argument;
            }

            seenPositional++;
        }

        return null;
    }

    // The user-supplied name on an attribute argument. Both
    // `NameColon` (`checkId: "..."`) and `NameEquals` (`CheckId = "..."`)
    // are accepted; an argument without either is positional and
    // returns null.
    private static string? GetArgumentName(AttributeArgumentSyntax argument)
    {
        return argument.NameEquals is not null
            ? argument.NameEquals.Name.Identifier.Text
            : argument.NameColon?.Name.Identifier.Text;
    }

    // True when the attribute's rightmost identifier is
    // `SuppressMessage` / `SuppressMessageAttribute` /
    // `UnconditionalSuppressMessage` /
    // `UnconditionalSuppressMessageAttribute`, with or without the
    // `Attribute` suffix. A `using SMA = ...
    // SuppressMessageAttribute;` alias is read as `SMA` and would
    // not match — the semantic-model check above is what catches
    // aliased names; this only fires when the binding failed and we
    // are already in fail-closed mode.
    private static bool IsSuppressMessageSimpleName(string? simpleName)
    {
        return simpleName is "SuppressMessage"
            or "SuppressMessageAttribute"
            or "UnconditionalSuppressMessage"
            or "UnconditionalSuppressMessageAttribute";
    }

    // Rightmost identifier of an `AttributeSyntax.Name` (case 0006
    // step 7 T3 point 2 review 4): peel `AliasQualifiedNameSyntax`
    // (`global::Foo`) and `QualifiedNameSyntax` (`Foo.Bar`)
    // layers until a `SimpleNameSyntax` sits at the bottom, then
    // return its identifier text. The unbound simple-name fallback
    // reads the rightmost piece only - an unbound
    // `[System.Diagnostics.CodeAnalysis.SuppressMessage(...)]`
    // reduces to "SuppressMessage" instead of the full path the
    // `Name.ToString()` read produced, so the simple-name fallback
    // counts the suppression instead of skipping it.
    private static string? RightmostName(NameSyntax? name)
    {
        while (true)
        {
            if (name is QualifiedNameSyntax qualified)
            {
                name = qualified.Right;
                continue;
            }

            if (name is AliasQualifiedNameSyntax aliased)
            {
                name = aliased.Name;
                continue;
            }

            break;
        }

        return name is IdentifierNameSyntax identifier ? identifier.Identifier.Text : null;
    }

    // Read the constant value of `checkId` and turn it into the rule
    // ID the SY-SUPPRESS finding names. A constant string is the
    // common shape (literal, `const`, or `nameof`); a non-constant
    // expression returns null (fail closed) so the report names the
    // ID-read failure rather than naming a wrong rule. The string is
    // trimmed of leading/trailing whitespace and of any `:` message
    // tail (`"CA2000:dispose carefully"` -> `"CA2000"`, the
    // convention the .NET libraries use).
    private static string? ExtractCheckId(Optional<object?> constant)
    {
        if (!constant.HasValue || constant.Value is not string raw)
        {
            return null;
        }

        int colon = raw.IndexOf(':', StringComparison.Ordinal);
        string head = colon < 0 ? raw : raw[..colon];
        return head.Trim();
    }

    // The 1-based line/column triple of a `TextSpan`: the line and
    // column of the first character (`StartLine`/`StartColumn`) and
    // the line of the last character of the span (`EndLine`, 1-based
    // on the line that contains the character). An empty span (zero
    // width) collapses to the line of `start` with `EndLine =
    // StartLine`. Used by the suppression scan to attach the
    // directive/attribute span to the SY-SUPPRESS finding.
    private static (int StartLine, int StartColumn, int EndLine) SpanAsLineColumn(SourceText text, TextSpan span)
    {
        LinePosition start = text.Lines.GetLinePosition(span.Start);
        int startLine = start.Line + 1;
        int startColumn = start.Character + 1;
        int endLine = startLine;
        if (span.Length > 0)
        {
            LinePosition end = text.Lines.GetLinePosition(span.End - 1);
            endLine = end.Line + 1;
        }

        return (startLine, startColumn, endLine);
    }
}