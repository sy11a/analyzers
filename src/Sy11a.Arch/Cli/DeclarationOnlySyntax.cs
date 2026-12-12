using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Sy11a.Arch.Cli;

// SYA1201 carve-out for declaration-only syntax (spec R-040a,
// docs/cases/0004-solution-analysis/spec.md, as amended for #910). jscpd reports
// Type 1/2 clones on real C# code; some of those clones are entirely made of
// declarations that cannot drift from the original through ordinary code logic, so the
// gate does not count them:
//
//   R1 a positional type (record, record struct, class, struct) with a `ParameterList`
//      and no members is declaration-only as a whole (attributes, keyword, type
//      parameters, constraint clauses, parameter list, base list, `;`), unless a
//      primary-constructor base type carries a non-data argument. The `ParameterList`
//      alone is always R1;
//   R2 any `AttributeList`;
//   R3 an auto-property: a `PropertyDeclarationSyntax` with an `AccessorList` whose
//      accessors all have no `Body` and no `ExpressionBody`, and whose initializer, if
//      any, is a data expression (a constant name is data, so `= new(Id: RuleId, ...)`
//      is data too);
//   R4 a collection expression, or an `InitializerExpressionSyntax` (collection,
//      object, dictionary/complex element), whose every element is a data element.
//      A data element is a data expression, or `[<data(s)>] = <data>` (implicit element
//      access assignment, as in `["SY-SUPPRESS"] = new RuleInfo(...)`), or
//      `Name = <data>` in an object initializer. The region is the collection /
//      initializer node itself, not the enclosing creation (so a dictionary created
//      with `new Dictionary<...>(StringComparer.Ordinal) { ... }` qualifies through
//      its initializer). A collection expression may open with one `with(...)` element
//      (C# collection-expression arguments, `[with(StringComparer.Ordinal), "a", "b"]`,
//      the IDE0028 rewrite of `new(StringComparer.Ordinal) { "a", "b" }`) when its every
//      argument is a data expression, as for the arguments of an object creation (#1334);
//   R5 any `UsingDirectiveSyntax`, whole node. That covers `using X;`,
//      `global using X;`, `using static X;`, and alias directives
//      (`using A = X;`, `global using A = X;`);
//   R6 the header of a namespace declaration, and only the header. For a
//      `FileScopedNamespaceDeclarationSyntax`: its `namespace` keyword, every token
//      of its `Name`, and its `;`. For a `NamespaceDeclarationSyntax`: its
//      `namespace` keyword, every token of its `Name`, and its `{`. The members of
//      the namespace and the closing `}` are NOT covered.
//   R7 a modifier token of a member declaration, and only the modifier tokens
//      themselves. Covers any token listed on the `Modifiers` of a
//      `MemberDeclarationSyntax`: methods, constructors, destructors, properties,
//      indexers, events, event fields, fields, operators, conversion operators,
//      and type / delegate / enum / record declarations. The token's parent is
//      the member itself, so `public`, `static`, `async`, `readonly`, `ref`, ...
//      on a member are declaration-only. The member's return type, name,
//      parameter list, base list, body and trailing trivia are NOT covered;
//      their tokens count toward the minimum. Local functions are statements,
//      not members, so their modifiers (e.g. `static` on a `LocalFunctionStatementSyntax`)
//      are not covered;
//   R8 an expression-bodied property, as a whole node: a `PropertyDeclarationSyntax`
//      with an `ExpressionBody` and no `AccessorList` whose `ExpressionBody.Expression`
//      is a data expression. The whole declaration counts as declaration-only, the `=>`
//      and the `;` included. A property with an accessor list is R3 instead, and a body
//      that is not data (`=> Make();`) is logic;
//   R9 the header of a method, and only the header. For a `MethodDeclarationSyntax`:
//      every token of its `ReturnType`, its `Identifier`, its `TypeParameterList`, its
//      `ParameterList` (the parentheses and every parameter, defaults included), its
//      `ExplicitInterfaceSpecifier` and every one of its `ConstraintClauses`. Its
//      `Body`, its `ExpressionBody` and its `;` are not covered by R9, and its
//      attributes are covered only by R2. A token inside the body never matches: the check
//      walks to the nearest method and compares the token's span against that method's
//      own nodes, so a lambda's parameter list inside a body is not the method's
//      parameter list. Local functions are statements, not methods, so their headers
//      are not covered. R9 depends on the clone span: a header token is
//      declaration-only unless the method has a body and the clone side covers the
//      method from that token through its end, so a method copied whole still fires;
//      only a header that a declaration run reaches without the body is exempt (#910
//      ruling, R-040a). A method with no body at all
//      (abstract, interface, partial declaration, extern) keeps R9 always: there is
//      no body to copy.
//   R10 a constant field: a `FieldDeclarationSyntax` with a `const` modifier whose every
//      declarator has an initializer that is a data expression, whole node (#1102). A run
//      of `private const string X = "...";` is a table of names, not logic. A non-const
//      field, or a const whose initializer is not data, is logic;
//   R11 a call-only switch-expression arm, whole node, and the `,` after it (#1102): an
//      arm with no `when` clause whose pattern is a constant, a discard or `or` / `not` of
//      those, and whose expression is exactly one invocation of a name or member-access
//      chain, with no other call, lambda or `?:` in the arm, and whose every argument is a
//      data expression, a name chain, or an index of a name chain by literals, `^literal`
//      or a range of literals / names (`args[1..]`; `args[i + 1..]` is logic) (`"quota" => Commands.Quota(args[1..]),`). A dispatch table of
//      such arms is a table, like the rows of R4. An arm that makes more than one call
//      (`A(B(x))`), or any other expression, is logic.
//
// R4 applies inside method bodies too: a collection expression or an initializer
// written in a body is the same region as one written in a field initializer. The
// rule is therefore deliberately narrow: the shapes that carry real logic — an
// object-initializer mapping (`new Dto { Id = src.Id, Name = src.Name }`), an
// identifier collection (`[a, b, c]`) and a forwarding property
// (`=> _inner.Value`) — read a camelCase source, so they are logic and not data.
//
// A method header is a declaration: the return type, the name and the parameters say
// what the method is and what it takes, and drift happens in the bodies, so the header
// does not count as logic. A method copied whole is the exception: then the header is
// copied too, and it counts (R9, #910).
//
// A data expression is a literal (string, char, numeric, `true`/`false`, `null`),
// `default`, a unary minus on a numeric literal, `+` of two data expressions, an
// object creation whose arguments (named or not) are all data expressions and whose
// initializer, if any, is an R4 region, a nested R4 collection, a tuple literal whose
// every member (named or not) is a data expression (`("CA1515", "error")`, #1334), or a
// constant name.
// A constant name is an identifier (`RuleId`) or a dotted chain of them
// (`RuleInputs.Diff`, `A.B.C`) whose ROOT identifier — the leftmost name — starts
// with an uppercase letter. The casing is the .NET naming convention: constants,
// static members and enum values are PascalCase, while locals, parameters and private
// fields are camelCase or _camelCase. A PascalCase name therefore looks like a
// constant and a camelCase one like a read of a local or a field. Without a semantic
// model a name cannot be told from a field read, so a PascalCase local or a PascalCase
// property read still slips through as data. That is accepted for a clone gate: a
// missed copy of a constant costs less than a false positive that blocks a merge. An
// invocation is never data — `Make()`, `A.B()`, `A[0]`, `A?.B`, `this.A` and `base.A`
// are logic, and so are generic names (`A<T>`). Anything else (lambdas, statements,
// method bodies, `?:`, `is`, casts, ...) is logic.
//
// `CountLogicTokens` counts the tokens of jscpd's exact span that lie outside these
// regions. The gate skips a clone when every touching side has fewer than
// `JscpdPolicy.MinTokens` tokens outside declaration-only syntax
// (R-040a, #710); the count is Roslyn's tokens on jscpd's exact span, trivia left
// out. jscpd still finds clones by its own token count; this count only decides the
// finding. The tree comes from `ClonePass.GetOrParseTree`, which resolves the path
// and parses the file once per `EmitFindings` call. A non-`.cs` file, a missing or
// out-of-range location, a read failure, a parse error, or disabled code all mean
// "not below the minimum" — the finding fires.
//
// Trivia (whitespace, comments, end-of-line, `#region`/`#endregion`) is not counted;
// a comment or blank line that jscpd included adds nothing to the count.
internal static class DeclarationOnlySyntax
{
    // The one count the gate calls: the number of tokens of jscpd's exact span that lie
    // outside declaration-only syntax. `tree` is the parsed head-side file; `span` is
    // the Roslyn `TextSpan` derived from jscpd's `startLoc`/`endLoc`. Only the tokens
    // that overlap `span` are counted: `DescendantTokens` picks by full span (trivia
    // included), so a token that only touches the span's edge is dropped here, and an
    // empty span never overlaps at all. Trivia is not a token and is left out.
    public static int CountLogicTokens(SyntaxTree tree, TextSpan span, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tree);
        int count = 0;
        SyntaxNode root = tree.GetRoot(cancellationToken);
        foreach (SyntaxToken token in root.DescendantTokens(span))
        {
            if (!token.Span.OverlapsWith(span))
            {
                continue;
            }

            if (!TokenInsideRegion(token, span))
            {
                count++;
            }
        }

        return count;
    }

    // True when there is text in the span that the parser kept as trivia instead
    // of tokens, so the count above cannot be trusted: the text of an inactive
    // `#if`/`#else` region is kept as `DisabledTextTrivia` and text the parser
    // skipped is kept as `SkippedTokensTrivia`. Such a side fails closed — the clone
    // stays a finding. `SkippedTokensTrivia` always comes with a parse error, and
    // `ClonePass.GetOrParseTree` already rejects a file with a parse error, so that
    // check is a guard behind it.
    public static bool HasDisabledCode(SyntaxTree tree, TextSpan span, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tree);
        SyntaxNode root = tree.GetRoot(cancellationToken);
        foreach (SyntaxTrivia trivia in root.DescendantTrivia(span))
        {
            if (trivia.IsKind(SyntaxKind.DisabledTextTrivia) || trivia.IsKind(SyntaxKind.SkippedTokensTrivia))
            {
                return true;
            }
        }

        return false;
    }

    // True when `token` lies inside any of R1..R11. R1..R5 and R8 are node regions and
    // ride the ancestor walk below; R6 and R7 are token-based; R9 is token-based too,
    // and it depends on the clone span, so it takes `span`; see
    // `TokenInNamespaceHeader`, `TokenIsMemberModifier` and `TokenInMethodHeader`. The
    // walk is over ancestors starting at the token's parent, because a token's region
    // is decided by the deepest enclosing declaration node that matches one of the
    // rules; trivia is ignored by considering only non-trivia tokens.
    private static bool TokenInsideRegion(SyntaxToken token, TextSpan span)
    {
        if (TokenInNamespaceHeader(token))
        {
            return true;
        }

        if (TokenIsMemberModifier(token))
        {
            return true;
        }

        if (TokenInMethodHeader(token, span))
        {
            return true;
        }

        if (TokenIsCallArmSeparator(token))
        {
            return true;
        }

        for (SyntaxNode? current = token.Parent; current is not null; current = current.Parent)
        {
            if (IsDeclarationOnly(current))
            {
                return true;
            }
        }

        return false;
    }

    // R1..R5, R8, R10 and R11 as one predicate. The check is structural — Roslyn syntax kinds and
    // accessor / initializer shapes — never a semantic model, because the gate parses
    // files in isolation and never resolves them against the project. Every region
    // keeps the whole-node span (the type head, the attribute list, the property's
    // `AccessorList`, the initializer / collection expression itself, the entire using
    // directive).
    private static bool IsDeclarationOnly(SyntaxNode node)
    {
        return node switch
        {
            // R1 (whole head): a positional type (record, record struct, class, struct)
            // with a `ParameterList` and no members is declaration-only as a whole. When
            // the base list has a primary-constructor base type with arguments
            // (`: Base(x)`), every argument must be a data expression; otherwise the
            // whole node is not declaration-only (the `ParameterList` alone still is).
            TypeDeclarationSyntax type when IsPositionalHead(type) => IsBaseListDataOnly(type),
            // R1 (parameter list): the parameter list of a positional type.
            ParameterListSyntax => node.Parent is TypeDeclarationSyntax,
            AttributeListSyntax => true,
            PropertyDeclarationSyntax property when IsAutoProperty(property) => true,
            // R8 (whole member): an expression-bodied property whose body is a data
            // expression. The whole node is declaration-only, the `=>` and the `;`
            // included.
            PropertyDeclarationSyntax expressionProperty
                when IsExpressionBodiedProperty(expressionProperty) => true,
            InitializerExpressionSyntax initializer when IsDataInitializer(initializer) => true,
            CollectionExpressionSyntax collection when IsDataCollection(collection) => true,
            UsingDirectiveSyntax => true,
            // R10: a constant field whose initializers are all data.
            FieldDeclarationSyntax field when IsDataConstField(field) => true,
            // R11: a switch-expression arm that is one call.
            SwitchExpressionArmSyntax arm when IsCallOnlyArm(arm) => true,
            _ => false,
        };
    }

    // R10: a `const` field whose every declarator has an initializer that is a data
    // expression. A declarator with no initializer cannot be a const, but fails closed.
    private static bool IsDataConstField(FieldDeclarationSyntax field)
    {
        if (!field.Modifiers.Any(static modifier => modifier.IsKind(SyntaxKind.ConstKeyword)))
        {
            return false;
        }

        foreach (VariableDeclaratorSyntax declarator in field.Declaration.Variables)
        {
            if (declarator.Initializer is null || !IsDataExpression(declarator.Initializer.Value))
            {
                return false;
            }
        }

        return true;
    }

    // R11: an arm with no `when` clause, a table pattern (`IsTablePattern`), and an expression that is
    // one invocation of a simple name or member-access chain; the arm holds that one
    // invocation and no lambda, anonymous method, conditional or nested switch.
    private static bool IsCallOnlyArm(SwitchExpressionArmSyntax arm)
    {
        if (arm.WhenClause is not null
            || !IsTablePattern(arm.Pattern)
            || arm.Expression is not InvocationExpressionSyntax invocation
            || !IsNameChain(invocation.Expression))
        {
            return false;
        }

        int calls = 0;
        foreach (SyntaxNode node in arm.Expression.DescendantNodesAndSelf())
        {
            if (node is InvocationExpressionSyntax)
            {
                calls++;
            }
            else if (node is AnonymousFunctionExpressionSyntax or ConditionalExpressionSyntax or SwitchExpressionSyntax
                or ObjectCreationExpressionSyntax or ImplicitObjectCreationExpressionSyntax)
            {
                return false;
            }
        }

        if (calls is not 1)
        {
            return false;
        }

        foreach (ArgumentSyntax argument in invocation.ArgumentList.Arguments)
        {
            if (!IsTableArgument(argument.Expression))
            {
                return false;
            }
        }

        return true;
    }

    // R11 pattern: a constant (literal or constant name), a discard, or `or` / `not`
    // combinations of those. Property, positional, `var`, type and relational patterns are logic.
    private static bool IsTablePattern(PatternSyntax pattern)
    {
        return pattern switch
        {
            DiscardPatternSyntax => true,
            ConstantPatternSyntax constant => IsDataExpression(constant.Expression),
            UnaryPatternSyntax unary => IsTablePattern(unary.Pattern),
            BinaryPatternSyntax binary when binary.IsKind(SyntaxKind.OrPattern) => IsTablePattern(binary.Left) && IsTablePattern(binary.Right),
            ParenthesizedPatternSyntax parenthesized => IsTablePattern(parenthesized.Pattern),
            _ => false,
        };
    }

    // R11 argument allow-list: a data expression, a name chain, or an element access on a
    // name chain whose index is a literal, `^literal`, or a range of literals / names.
    private static bool IsTableArgument(ExpressionSyntax expression)
    {
        return expression switch
        {
            ElementAccessExpressionSyntax access => IsNameChain(access.Expression)
                && access.ArgumentList.Arguments.All(static argument => IsTableIndex(argument.Expression)),
            _ => IsDataExpression(expression) || IsNameChain(expression),
        };
    }

    private static bool IsTableIndex(ExpressionSyntax expression)
    {
        return expression switch
        {
            RangeExpressionSyntax range => (range.LeftOperand is null || IsTableBound(range.LeftOperand))
                && (range.RightOperand is null || IsTableBound(range.RightOperand)),
            _ => IsTableBound(expression),
        };
    }

    private static bool IsTableBound(ExpressionSyntax expression)
    {
        return expression switch
        {
            LiteralExpressionSyntax literal => literal.IsKind(SyntaxKind.NumericLiteralExpression),
            PrefixUnaryExpressionSyntax hat when hat.IsKind(SyntaxKind.IndexExpression) => hat.Operand is LiteralExpressionSyntax,
            _ => IsNameChain(expression),
        };
    }

    // `A` or `A.B.C` (identifier and member-access nodes only): the callee of a call arm.
    private static bool IsNameChain(ExpressionSyntax expression)
    {
        return expression switch
        {
            IdentifierNameSyntax => true,
            MemberAccessExpressionSyntax { RawKind: (int)SyntaxKind.SimpleMemberAccessExpression } access => IsNameChain(access.Expression),
            _ => false,
        };
    }

    // R11: the `,` that follows a call-only arm belongs to the arm.
    private static bool TokenIsCallArmSeparator(SyntaxToken token)
    {
        if (!token.IsKind(SyntaxKind.CommaToken) || token.Parent is not SwitchExpressionSyntax switchExpression)
        {
            return false;
        }

        for (SyntaxNode? node = token.GetPreviousToken().Parent; node is not null && node != switchExpression; node = node.Parent)
        {
            if (node is SwitchExpressionArmSyntax arm)
            {
                return arm.Parent == switchExpression && arm.GetLastToken().GetNextToken() == token && IsCallOnlyArm(arm);
            }
        }

        return false;
    }

    // R1: a positional type is a `TypeDeclarationSyntax` whose `ParameterList` is set and
    // whose `Members` list is empty (no body, or an empty `{ }`). The check covers
    // record, record struct, class, and struct uniformly — `RecordDeclarationSyntax` is
    // a subclass of `TypeDeclarationSyntax`, so the single `is` predicate handles all of
    // them.
    private static bool IsPositionalHead(TypeDeclarationSyntax type)
        => type.ParameterList is not null && type.Members.Count is 0;

    // R1 helper: when the type's base list contains a `PrimaryConstructorBaseTypeSyntax`
    // (the `: Base(x)` form), every argument must be a data expression. An empty or
    // missing base list, or one with only `SimpleBaseTypeSyntax` interfaces, is
    // declaration-only as a whole.
    private static bool IsBaseListDataOnly(TypeDeclarationSyntax type)
    {
        BaseListSyntax? baseList = type.BaseList;
        if (baseList is null)
        {
            return true;
        }

        foreach (BaseTypeSyntax baseType in baseList.Types)
        {
            if (baseType is PrimaryConstructorBaseTypeSyntax primaryBase
                && !AllArgumentsAreData(primaryBase.ArgumentList))
            {
                return false;
            }
        }

        return true;
    }

    // R6: the namespace header. For a `FileScopedNamespaceDeclarationSyntax` the header
    // is the `namespace` keyword, every token of the `Name`, and the `;`. For a
    // `NamespaceDeclarationSyntax` it is the `namespace` keyword, every token of the
    // `Name`, and the `{`. Members (and the closing `}`) are not covered. Walking
    // ancestors to the namespace node from any member would still land on a namespace
    // node, hence the token-based check below: the token's nearest
    // `BaseNamespaceDeclarationSyntax` ancestor whose header contains the token.
    private static bool TokenInNamespaceHeader(SyntaxToken token)
    {
        BaseNamespaceDeclarationSyntax? namespaceDecl = token.Parent?
            .FirstAncestorOrSelf<BaseNamespaceDeclarationSyntax>();
        if (namespaceDecl is null)
        {
            return false;
        }

        return namespaceDecl switch
        {
            FileScopedNamespaceDeclarationSyntax fileScoped => token.Span.End <= fileScoped.SemicolonToken.Span.End,
            NamespaceDeclarationSyntax namespaceBlock => token.Span.End <= namespaceBlock.OpenBraceToken.Span.End,
            _ => false,
        };
    }

    // R7: a modifier token of a member declaration. The token's parent is the member
    // declaration node itself (modifiers are direct children of the member), and
    // `SyntaxTokenList.Contains` compares by token identity, so a `static` inside a
    // lambda or a `ref` on an argument does not match. `MemberDeclarationSyntax` is the
    // base class for methods, constructors, destructors, properties, indexers, events,
    // event fields, fields, operators, conversion operators, and type / delegate /
    // enum / record declarations; local functions are `LocalFunctionStatementSyntax`
    // statements, not members, so their `Modifiers` are intentionally not covered here.
    private static bool TokenIsMemberModifier(SyntaxToken token)
        => token.Parent is MemberDeclarationSyntax member && member.Modifiers.Contains(token);

    // R9: the header of a method. The token's nearest `MethodDeclarationSyntax`
    // ancestor is the method the token belongs to, and the token is covered when it
    // lies inside one of that method's own header parts: the `ReturnType`, the
    // `Identifier`, the `TypeParameterList`, the `ParameterList` (the parentheses and
    // every parameter, defaults included), the `ExplicitInterfaceSpecifier` and the
    // `ConstraintClauses`. The check is by span containment of those exact nodes and
    // not by syntax kind, so a lambda's parameter list inside the body is not the
    // method's parameter list and never matches; the `Body`, the `ExpressionBody`, the
    // `;` are not covered either (the attributes are R2). Local functions are
    // `LocalFunctionStatementSyntax` statements, not methods, so their headers are not
    // covered here. A header token is declaration-only unless the clone side covers
    // the method from that token through its end (`CoversWholeMethod`): a method
    // copied whole still fires; only a header that a declaration run reaches without
    // the body is exempt (#910 ruling, R-040a). That is what `span` is for.
    private static bool TokenInMethodHeader(SyntaxToken token, TextSpan span)
    {
        MethodDeclarationSyntax? method = token.Parent?
            .FirstAncestorOrSelf<MethodDeclarationSyntax>();
        if (method is null)
        {
            return false;
        }

        if (CoversWholeMethod(method, token, span))
        {
            return false;
        }

        if (method.Identifier == token)
        {
            return true;
        }

        if (IsTokenInside(method.ReturnType, token)
            || IsTokenInside(method.TypeParameterList, token)
            || IsTokenInside(method.ParameterList, token)
            || IsTokenInside(method.ExplicitInterfaceSpecifier, token))
        {
            return true;
        }

        foreach (TypeParameterConstraintClauseSyntax constraint in method.ConstraintClauses)
        {
            if (IsTokenInside(constraint, token))
            {
                return true;
            }
        }

        return false;
    }

    // #910 (R-040a, amended): a clone side that covers a method's header AND its
    // whole body copies the method whole, so the header tokens count as logic: the
    // copy can drift in its return type, its name or its parameters too. A header that
    // the clone reaches without the body (a `RuleInfo` initializer, then
    // `Needs => RuleInputs.Diff;`, then the `CheckAsync` header without its body)
    // stays declaration-only: the body, where a copy's cost lies, is not in the clone.
    // The method must have a body: an abstract, interface, partial or extern method
    // has none, so there is nothing to copy and R9 keeps it declaration-only. The
    // span that is compared runs from the header token to the end of the method, so
    // it covers the block body, or the expression body and its `;`. It starts at the
    // token, not at the return type: a clone that starts after a differing return
    // type and runs through the body still copies the name, the parameters and the
    // body, and those header tokens count.
    private static bool CoversWholeMethod(MethodDeclarationSyntax method, SyntaxToken token, TextSpan span)
    {
        if (method.Body is null && method.ExpressionBody is null)
        {
            return false;
        }

        return span.Contains(TextSpan.FromBounds(token.SpanStart, method.Span.End));
    }

    // True when the token's own span lies inside the node's span. The node's `Span`
    // runs from its first token to its last, so every token of the node is inside it.
    private static bool IsTokenInside(SyntaxNode? node, SyntaxToken token)
        => node?.Span.Contains(token.Span) is true;

    // R3: an auto-property is a property with an `AccessorList`, every accessor has
    // neither `Body` nor `ExpressionBody`, and the initializer, when present, is a
    // data expression (a literal, `default`, a unary minus on a numeric literal, a
    // nested R4 collection / R4 initializer, or a constant name).
    private static bool IsAutoProperty(PropertyDeclarationSyntax property)
    {
        AccessorListSyntax? accessors = property.AccessorList;
        if (accessors is null)
        {
            return false;
        }

        foreach (AccessorDeclarationSyntax accessor in accessors.Accessors)
        {
            if (accessor.Body is not null || accessor.ExpressionBody is not null)
            {
                return false;
            }
        }

        EqualsValueClauseSyntax? initializer = property.Initializer;
        return initializer is null || IsDataExpression(initializer.Value);
    }

    // R8: an expression-bodied property is a property with an `ExpressionBody` and no
    // `AccessorList` whose body is a data expression. The whole declaration is
    // declaration-only then, the `=>` and the `;` included. A property with an
    // accessor list is R3 instead, and a body that is not data (`=> Make();`) is logic.
    private static bool IsExpressionBodiedProperty(PropertyDeclarationSyntax property)
    {
        ArrowExpressionClauseSyntax? expressionBody = property.ExpressionBody;
        if (expressionBody is null || property.AccessorList is not null)
        {
            return false;
        }

        return IsDataExpression(expressionBody.Expression);
    }

    // R4: every element is a data element. A data element is a data expression, or
    // `[<data(s)>] = <data>` (implicit element access assignment, as in
    // `["SY-SUPPRESS"] = new RuleInfo(...)`), or `Name = <data>` in an object
    // initializer. The kind check rejects `WithInitializerExpressionSyntax` (records /
    // `with { X = ... }`); the gate counts those as logic.
    private static bool IsDataInitializer(InitializerExpressionSyntax initializer)
    {
        if (initializer.IsKind(SyntaxKind.WithInitializerExpression))
        {
            return false;
        }

        foreach (SyntaxNode element in initializer.Expressions)
        {
            if (element is AssignmentExpressionSyntax assignment
                && assignment.OperatorToken.IsKind(SyntaxKind.EqualsToken)
                && IsDataExpression(assignment.Right))
            {
                if (assignment.Left is ImplicitElementAccessSyntax implicitElement
                    && AllArgumentsAreData(implicitElement.ArgumentList))
                {
                    continue;
                }

                if (assignment.Left is IdentifierNameSyntax
                    && IsDataExpression(assignment.Right))
                {
                    continue;
                }

                return false;
            }

            if (!IsDataExpression(element))
            {
                return false;
            }
        }

        return true;
    }

    // R4: a collection expression (`[a, b, c]`) is data-only when every element is an
    // `ExpressionElementSyntax` whose expression is a data expression. The first element
    // may instead be a `with(...)` element whose every argument is a data expression, the
    // same check as the arguments of an object creation (`[with(StringComparer.Ordinal),
    // "a"]` is the collection-expression form of `new(StringComparer.Ordinal) { "a" }`,
    // #1334). A spread element (`..x`), a `with(...)` that is not first or has a non-data
    // argument, a `CollectionElementSyntax` of any other kind, or any non-data element
    // makes the whole collection expression logic.
    private static bool IsDataCollection(CollectionExpressionSyntax collection)
    {
        for (int index = 0; index < collection.Elements.Count; index++)
        {
            CollectionElementSyntax element = collection.Elements[index];
            if (index is 0 && element is WithElementSyntax withElement)
            {
                if (!AllArgumentsAreData(withElement.ArgumentList))
                {
                    return false;
                }

                continue;
            }

            if (element is not ExpressionElementSyntax expressionElement)
            {
                return false;
            }

            if (!IsDataExpression(expressionElement.Expression))
            {
                return false;
            }
        }

        return true;
    }

    // A data expression: a literal, `default`, a unary minus on a numeric literal,
    // `+` of two data expressions, an object creation whose arguments (named or not)
    // are all data expressions and whose initializer, if any, is an R4 region or a
    // nested R4 collection, a collection expression or an initializer whose elements
    // are data, a tuple literal whose every member (named or not) is a data expression
    // (a row of a `(string Id, string Rule)[]` table, #1334), or a name that is a
    // constant name (see `IsConstantName`). Anything else (invocations, element access, conditional access, `this.` / `base.`,
    // generic names, lambdas, statements, method bodies, `?:`, `is`, casts, ...) is
    // logic.
    private static bool IsDataExpression(SyntaxNode? node)
    {
        return node switch
        {
            LiteralExpressionSyntax literalExpression => literalExpression.IsKind(SyntaxKind.StringLiteralExpression)
                || literalExpression.IsKind(SyntaxKind.CharacterLiteralExpression)
                || literalExpression.IsKind(SyntaxKind.NumericLiteralExpression)
                || literalExpression.IsKind(SyntaxKind.TrueLiteralExpression)
                || literalExpression.IsKind(SyntaxKind.FalseLiteralExpression)
                || literalExpression.IsKind(SyntaxKind.NullLiteralExpression)
                || literalExpression.IsKind(SyntaxKind.DefaultLiteralExpression),
            DefaultExpressionSyntax => true,
            PrefixUnaryExpressionSyntax unary when unary.OperatorToken.IsKind(SyntaxKind.MinusToken) => IsNumericLiteral(unary.Operand),
            BinaryExpressionSyntax binary when binary.OperatorToken.IsKind(SyntaxKind.PlusToken) => IsDataExpression(binary.Left) && IsDataExpression(binary.Right),
            ObjectCreationExpressionSyntax creation => IsObjectCreationData(creation.ArgumentList, creation.Initializer),
            ImplicitObjectCreationExpressionSyntax implicitCreation => IsObjectCreationData(implicitCreation.ArgumentList, implicitCreation.Initializer),
            CollectionExpressionSyntax collection => IsDataCollection(collection),
            InitializerExpressionSyntax initializer => IsDataInitializer(initializer),
            TupleExpressionSyntax tuple => AllAreData(tuple.Arguments),
            IdentifierNameSyntax identifier when IsConstantName(identifier) => true,
            MemberAccessExpressionSyntax memberAccess when IsConstantName(memberAccess) => true,
            _ => false,
        };
    }

    // A constant name: an identifier (`RuleId`) or a dotted chain of identifiers
    // (`RuleInputs.Diff`, `A.B.C`) whose ROOT identifier — the leftmost name — starts
    // with an uppercase letter. The casing is the .NET naming convention: constants,
    // static members and enum values are PascalCase, while locals, parameters and
    // private fields are camelCase or _camelCase. A PascalCase name therefore looks
    // like a constant and a camelCase one like a read of a local or a field. The gate
    // parses files in isolation and never resolves them against the project, so it
    // cannot tell a constant from a property read: a PascalCase local or a PascalCase
    // property read slips through as data. That is accepted for a clone gate — a
    // missed copy of a constant costs less than a false positive that blocks a merge.
    // R4 applies inside method bodies too, so the rule is deliberately narrow: an
    // object-initializer mapping (`new Dto { Id = src.Id }`), an identifier collection
    // (`[a, b, c]`) and a forwarding property (`=> _inner.Value`) are logic. An
    // invocation is never data, and neither is `this.A`, `base.A` or a generic name
    // (`A<T>`): their expression is not a name.
    private static bool IsConstantName(SyntaxNode? node)
    {
        if (node is IdentifierNameSyntax identifier)
        {
            return StartsUpperCase(identifier.Identifier.ValueText);
        }

        return node is MemberAccessExpressionSyntax memberAccess
            && memberAccess.IsKind(SyntaxKind.SimpleMemberAccessExpression)
            && memberAccess.Name is IdentifierNameSyntax
            && IsConstantName(memberAccess.Expression);
    }

    // True when the first character of `value` is an uppercase letter.
    private static bool StartsUpperCase(string value)
        => value.Length > 0 && char.IsUpper(value[0]);

    // R4 + object-creation helper: every argument is a data expression and, when the
    // creation carries an initializer, that initializer is also an R4 region. Pulled
    // out so `IsDataExpression` keeps the `case X: return` shape Roslynator wants.
    private static bool IsObjectCreationData(BaseArgumentListSyntax? argumentList, InitializerExpressionSyntax? initializer)
    {
        if (!AllArgumentsAreData(argumentList))
        {
            return false;
        }

        return initializer is null || IsDataInitializer(initializer);
    }

    private static bool IsNumericLiteral(SyntaxNode? node)
        => node is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.NumericLiteralExpression);

    // Walk `argumentList`'s arguments and, when named, the value half; rejects when
    // any is missing or non-data. A non-existent argument list (`null`) is allowed on
    // a parameterless object creation. Accepts both `ArgumentListSyntax` (parens) and
    // `BracketedArgumentListSyntax` (square brackets), so the implicit element access
    // `[<data(s)>]` of a dictionary initializer is checked the same way as a call.
    private static bool AllArgumentsAreData(BaseArgumentListSyntax? argumentList)
        => argumentList is null || AllAreData(argumentList.Arguments);

    // True when every argument's expression (the value half, when named) is a data
    // expression. Shared by argument lists and by the members of a tuple literal, so a
    // tuple row is checked exactly as the arguments of an object creation.
    private static bool AllAreData(SeparatedSyntaxList<ArgumentSyntax> arguments)
    {
        foreach (ArgumentSyntax argument in arguments)
        {
            if (!IsDataExpression(argument.Expression))
            {
                return false;
            }
        }

        return true;
    }
}
