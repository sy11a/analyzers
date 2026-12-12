// Port of @conventional-commits/parser 0.4.1 (ISC License,
// Copyright (c) 2020, Contributors), lib/parser.js.
// The full licence text is in THIRD-PARTY-NOTICES.md.

using System.Runtime.CompilerServices;
using System.Text;

namespace Sy11a.Git.ReleasePlease;

// The grammar of the conventional commits, as the JavaScript parser reads it:
// the summary of the message, and the body and the footers after it.
internal static class CommitParser
{
    // The deepest body the port parses. The JavaScript recurses once per
    // body line and runs out of stack on a body of more than about 6200
    // lines (node v24 measured between 6200 and 7800 lines); the parser
    // throws there, and release-please drops the commit it could not read.
    // The port stops at 5000 lines, below the measured limit of the
    // JavaScript, so it never says "parses" where release-please may drop.
    private const int MaxBodyDepth = 5000;

    // The error of a body deeper than the bound of the port. The bound is
    // conservative: the real limit of the JavaScript depends on the JIT tier
    // and on the stack of the caller, so the message says "may" and names
    // the bound the gate stops at.
    internal const string DepthBoundMessage =
        "release-please's parser may run out of stack on a body of this size; the gate stops at 5000 body lines";

    /*
    * <message>       ::= <summary>, <newline>+, <body>, (<newline>+, <footer>)*
    *                  |  <summary>, (<newline>+, <footer>)*
    *                  |  <summary>, <newline>*
    *
    */
    public static AstNode Parse(string commitText, ParseDeadline? deadline = null)
    {
        Scanner scanner = new(JsText.Trim(commitText));
        List<AstNode> children = [];
        AstNode node = scanner.Enter("message", children);

        // <summary> ...
        children.Add(Required(Summary(scanner)));

        if (scanner.Eof())
        {
            return scanner.Exit(node);
        }

        // ... <newline>* <body> ...
        children.Add(Required(Newline(scanner)));
        ParseStep? bodyStep = Body(scanner, 1, deadline);
        if (bodyStep.IsError)
        {
            bodyStep = null;
        }
        else
        {
            children.Add(bodyStep.Node);
        }

        if (scanner.Eof())
        {
            return scanner.Exit(node);
        }

        //  ... <newline>* <footer>+
        if (bodyStep is not null)
        {
            children.Add(Required(Newline(scanner)));
        }

        while (!scanner.Eof())
        {
            ParseStep footerStep = Footer(scanner);
            if (footerStep.IsError)
            {
                break;
            }

            children.Add(footerStep.Node);
            ParseStep footerNewline = Newline(scanner);
            if (footerNewline.IsError)
            {
                break;
            }

            children.Add(footerNewline.Node);
        }

        return scanner.Exit(node);
    }

    /*
    * <summary>      ::= <type> "(" <scope> ")" ["!"] ":" <whitespace>* <text>
    *                 |  <type> ["!"] ":" <whitespace>* <text>
    *
    */
    private static ParseStep Summary(Scanner scanner)
    {
        List<AstNode> children = [];
        AstNode node = scanner.Enter("summary", children);

        // <type> ...
        ParseStep typeStep = Type(scanner);
        if (typeStep.IsError)
        {
            return typeStep;
        }

        children.Add(typeStep.Node);

        // ... "(" <scope> ")" ...
        ParseStep? scopeStep = Scope(scanner);
        if (scopeStep.IsError)
        {
            scopeStep = null;
        }
        else
        {
            children.Add(scopeStep.Node);
        }

        // ... ["!"] ...
        ParseStep? breakingStep = BreakingChange(scanner);
        if (breakingStep.IsError)
        {
            breakingStep = null;
        }
        else
        {
            children.Add(breakingStep.Node);
        }

        // ... ":" ...
        ParseStep separatorStep = Separator(scanner);
        if (separatorStep.IsError)
        {
            string?[] expectedTokens = [scopeStep is null ? "(" : null, breakingStep is null ? "!" : null, ":"];
            return ParseStep.FromError(scanner.Abort(node, expectedTokens));
        }

        children.Add(separatorStep.Node);

        // ... <whitespace>* ...
        ParseStep whitespaceStep = Whitespace(scanner);
        if (!whitespaceStep.IsError)
        {
            children.Add(whitespaceStep.Node);
        }

        // ... <text>
        children.Add(Required(Text(scanner)));

        return ParseStep.FromNode(scanner.Exit(node));
    }

    /*
    * <type>         ::= 1*<any UTF8-octets except newline or parens or ["!"] ":" or whitespace>
    */
    private static ParseStep Type(Scanner scanner)
    {
        AstNode node = scanner.Enter("type", string.Empty);
        string value = RunOf(
            scanner,
            static token
                => CharChecks.IsParens(token)
                || CharChecks.IsWhitespace(token)
                || CharChecks.IsNewline(token)
                || token is "!" or ":");

        node.Value = value;
        if (value.Length is 0)
        {
            return ParseStep.FromError(scanner.Abort(node));
        }

        return ParseStep.FromNode(scanner.Exit(node));
    }

    /*
    * <text>         ::= 1*<any UTF8-octets except newline>
    */
    private static ParseStep Text(Scanner scanner)
    {
        AstNode node = scanner.Enter("text", string.Empty);
        string value = RunOf(scanner, static token => CharChecks.IsNewline(token));

        node.Value = value;
        return ParseStep.FromNode(scanner.Exit(node));
    }

    /*
    * "(" <scope> ")"        ::= 1*<any UTF8-octets except newline or parens>
    */
    private static ParseStep Scope(Scanner scanner)
    {
        if (scanner.Peek() is not "(")
        {
            return ParseStep.FromError(scanner.Abort(scanner.Enter("scope", string.Empty)));
        }

        _ = scanner.Next();

        AstNode node = scanner.Enter("scope", string.Empty);
        string value = RunOf(
            scanner,
            static token => CharChecks.IsParens(token) || CharChecks.IsNewline(token));

        node.Value = value;
        if (scanner.Peek() is not ")")
        {
            throw new ConventionalCommitParseException(scanner.Abort(node, [")"]));
        }

        _ = scanner.Exit(node);
        _ = scanner.Next();

        if (value.Length is 0)
        {
            return ParseStep.FromError(scanner.Abort(node));
        }

        return ParseStep.FromNode(node);
    }

    /*
    * <body>          ::= [<any body-text except pre-footer>], <newline>, <body>*
    *                  | [<any body-text except pre-footer>]
    *
    * The depth is the number of the body line the call reads: the first
    * call, from `Parse`, reads the first line.
    */
    private static ParseStep Body(Scanner scanner, int depth, ParseDeadline? deadline)
    {
        EnsureBodyDepth(depth, deadline);

        List<AstNode> children = [];
        AstNode node = scanner.Enter("body", children);

        // check except <pre-footer> condition:
        ParseStep preFooterStep = PreFooter(scanner);
        if (!preFooterStep.IsError)
        {
            return ParseStep.FromError(scanner.Abort(node));
        }

        // ["BREAKING CHANGE", ":", <whitespace>*]
        ParseStep breakingStep = BreakingChange(scanner, allowBang: false);
        if (!breakingStep.IsError && scanner.Peek() is ":")
        {
            children.Add(breakingStep.Node);
            children.Add(Required(Separator(scanner)));
            ParseStep whitespaceStep = Whitespace(scanner);
            if (!whitespaceStep.IsError)
            {
                children.Add(whitespaceStep.Node);
            }
        }

        // [<text>]
        children.Add(Required(Text(scanner)));

        // <newline>, <body>*
        ParseStep newlineStep = Newline(scanner);
        if (!newlineStep.IsError)
        {
            ParseStep recursiveBody = Body(scanner, depth + 1, deadline);
            if (recursiveBody.IsError)
            {
                _ = scanner.Abort(newlineStep.Node);
            }
            else
            {
                children.Add(newlineStep.Node);
                children.AddRange(recursiveBody.Node.Children ?? []);
            }
        }

        return ParseStep.FromNode(scanner.Exit(node));
    }

    // The body is deeper than the bound of the port: the JavaScript throws
    // near there, and release-please drops the commit it could not read. The
    // port throws a parse error, so the commit is dropped the same way.
    //
    // A stack of the thread that is nearly gone is not a property of the
    // message but of the tool: it throws InsufficientExecutionStackException,
    // which the rule turns into a problem of the run, not into a finding.
    private static void EnsureBodyDepth(int depth, ParseDeadline? deadline)
    {
        deadline?.ThrowIfExpired();

        if (depth > MaxBodyDepth)
        {
            throw new ConventionalCommitParseException(DepthBoundMessage);
        }

        RuntimeHelpers.EnsureSufficientExecutionStack();
    }

    /*
    * <newline>*, <footer>+
    */
    private static ParseStep PreFooter(Scanner scanner)
    {
        // The JavaScript keeps no child here: the footers it reads are only a
        // look-ahead for the body.
        AstNode node = scanner.Enter("pre-footer", []);
        while (!scanner.Eof())
        {
            _ = Newline(scanner);
            ParseStep footerStep = Footer(scanner);
            if (footerStep.IsError)
            {
                return ParseStep.FromError(scanner.Abort(node));
            }
        }

        return ParseStep.FromNode(scanner.Exit(node));
    }

    /*
    * <footer>       ::= <token> <separator> <whitespace>* <value>
    */
    private static ParseStep Footer(Scanner scanner)
    {
        List<AstNode> children = [];
        AstNode node = scanner.Enter("footer", children);

        // <token>
        ParseStep tokenStep = Token(scanner);
        if (tokenStep.IsError)
        {
            return tokenStep;
        }

        children.Add(tokenStep.Node);

        // <separator>
        ParseStep separatorStep = Separator(scanner);
        if (separatorStep.IsError)
        {
            _ = scanner.Abort(node);
            return separatorStep;
        }

        children.Add(separatorStep.Node);

        // <whitespace>*
        ParseStep whitespaceStep = Whitespace(scanner);
        if (!whitespaceStep.IsError)
        {
            children.Add(whitespaceStep.Node);
        }

        // <value>
        ParseStep valueStep = Value(scanner);
        if (valueStep.IsError)
        {
            _ = scanner.Abort(node);
            return valueStep;
        }

        children.Add(valueStep.Node);

        return ParseStep.FromNode(scanner.Exit(node));
    }

    /*
    * <token>        ::= <breaking-change>
    *                 |  <type>, "(" <scope> ")", ["!"]
    *                 |  <type>
    */
    private static ParseStep Token(Scanner scanner)
    {
        List<AstNode> children = [];
        AstNode node = scanner.Enter("token", children);

        // "BREAKING CHANGE"
        ParseStep breakingStep = BreakingChange(scanner);
        if (breakingStep.IsError)
        {
            _ = scanner.Abort(node);
        }
        else
        {
            children.Add(breakingStep.Node);
            return ParseStep.FromNode(scanner.Exit(node));
        }

        // <type>
        ParseStep typeStep = Type(scanner);
        if (typeStep.IsError)
        {
            return typeStep;
        }

        children.Add(typeStep.Node);

        // "(" <scope> ")"
        ParseStep scopeStep = Scope(scanner);
        if (!scopeStep.IsError)
        {
            children.Add(scopeStep.Node);
        }

        // ["!"]
        ParseStep bangStep = BreakingChange(scanner);
        if (!bangStep.IsError)
        {
            children.Add(bangStep.Node);
        }

        return ParseStep.FromNode(scanner.Exit(node));
    }

    /*
    * <breaking-change> ::= "!" | "BREAKING CHANGE" | "BREAKING-CHANGE"
    *
    * Note: "!" is only allowed in <footer> and <summary>, not <body>.
    */
    private static ParseStep BreakingChange(Scanner scanner, bool allowBang = true)
    {
        AstNode node = scanner.Enter("breaking-change", string.Empty);
        string value = string.Empty;
        if (scanner.Peek() is "!" && allowBang)
        {
            value = scanner.Next();
        }
        else if (scanner.PeekLiteral("BREAKING CHANGE") || scanner.PeekLiteral("BREAKING-CHANGE"))
        {
            value = scanner.Next("BREAKING CHANGE".Length);
        }

        node.Value = value;
        if (value.Length is 0)
        {
            return ParseStep.FromError(scanner.Abort(node, ["BREAKING CHANGE"]));
        }

        return ParseStep.FromNode(scanner.Exit(node));
    }

    /*
    * <value>        ::= <text> <continuation>*
    *                 |  <text>
    */
    private static ParseStep Value(Scanner scanner)
    {
        List<AstNode> children = [];
        AstNode node = scanner.Enter("value", children);
        children.Add(Required(Text(scanner)));

        // <continuation>*
        while (true)
        {
            ParseStep continuationStep = Continuation(scanner);
            if (continuationStep.IsError)
            {
                break;
            }

            children.Add(continuationStep.Node);
        }

        return ParseStep.FromNode(scanner.Exit(node));
    }

    /*
    * <newline> <whitespace> <text>
    */
    private static ParseStep Continuation(Scanner scanner)
    {
        List<AstNode> children = [];
        AstNode node = scanner.Enter("continuation", children);

        // <newline>
        ParseStep newlineStep = Newline(scanner);
        if (newlineStep.IsError)
        {
            return newlineStep;
        }

        children.Add(newlineStep.Node);

        // <whitespace> <text>
        ParseStep whitespaceStep = Whitespace(scanner);
        if (whitespaceStep.IsError)
        {
            _ = scanner.Abort(node);
            return whitespaceStep;
        }

        children.Add(whitespaceStep.Node);
        children.Add(Required(Text(scanner)));

        return ParseStep.FromNode(scanner.Exit(node));
    }

    /*
    * <separator>    ::= ":" | " #"
    */
    private static ParseStep Separator(Scanner scanner)
    {
        AstNode node = scanner.Enter("separator", string.Empty);

        // ':'
        if (scanner.Peek() is ":")
        {
            node.Value = scanner.Next();
            return ParseStep.FromNode(scanner.Exit(node));
        }

        // ' #'
        if (scanner.Peek() is " ")
        {
            _ = scanner.Next();
            if (scanner.Peek() is "#")
            {
                _ = scanner.Next();
                node.Value = " #";
                return ParseStep.FromNode(scanner.Exit(node));
            }

            return ParseStep.FromError(scanner.Abort(node));
        }

        return ParseStep.FromError(scanner.Abort(node));
    }

    /*
    * <whitespace>+   ::= <ZWNBSP> | <TAB> | <VT> | <FF> | <SP> | <NBSP> | <USP>
    */
    private static ParseStep Whitespace(Scanner scanner)
        => RunNode(scanner, "whitespace", static token => !CharChecks.IsWhitespace(token), [" "]);

    /*
    * <newline>+       ::= [<CR>], <LF>
    */
    private static ParseStep Newline(Scanner scanner)
        => RunNode(scanner, "newline", static token => !CharChecks.IsNewline(token), ["<CR><LF>", "<LF>"]);

    // A step that must not fail: the JavaScript throws the error of the step.
    private static AstNode Required(ParseStep step)
    {
        if (step.IsError)
        {
            throw new ConventionalCommitParseException(step.ErrorMessage);
        }

        return step.Node;
    }

    // The run of tokens the scanner gathers before the place where the given
    // predicate stops it: `type`, `text` and `scope` gather it with one and
    // the same loop of the JavaScript, and the loop asks `eof` first, as the
    // JavaScript asks it, so a stop that lets the empty token of the end pass
    // still ends the run. `whitespace` and `newline` also use the loop; for
    // them the eof check is new but harmless, because the end-of-text token
    // is empty and their predicates reject it anyway.
    private static string RunOf(Scanner scanner, Func<string, bool> stops)
    {
        // A builder, not `value += token`: the concatenation copied the run
        // once per token, so a long line made the parse quadratic.
        StringBuilder value = new();
        while (!scanner.Eof() && !stops(scanner.Peek()))
        {
            _ = value.Append(scanner.Next());
        }

        return value.ToString();
    }

    // The node of a run of tokens: its value is the run, and a run that is
    // empty is an error that names the tokens the grammar expected.
    private static ParseStep RunNode(Scanner scanner, string type, Func<string, bool> stops, string?[] expectedTokens)
    {
        AstNode node = scanner.Enter(type, string.Empty);
        string value = RunOf(scanner, stops);
        node.Value = value;
        if (value.Length is 0)
        {
            return ParseStep.FromError(scanner.Abort(node, expectedTokens));
        }

        return ParseStep.FromNode(scanner.Exit(node));
    }
}
