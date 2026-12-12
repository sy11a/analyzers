using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Sy11a.Analyzers.TestGate;

// SYT0010 (#1119): in a test project or in test support, a string literal that
// spells the version of a package the solution pins. The pins are the ones the
// solution itself declares: its own Directory.Packages.props, the file central
// package management reads, handed to the compiler as an additional file by the
// package's buildTransitive target (the nearest one above the project, the
// lookup NuGet does). A solution without that file is silent: there is no pin
// to compare a literal with. Our own repository gets the file the same way,
// through the in-tree targets, so it is checked against its own pins.
//
// The decision is one table. A version literal is a literal that is a version
// on its own. A version inside a longer literal is out of the table's reach,
// except one spelled as `<id>/<ver>` or `<id>.<ver>` for a pinned id (a path
// such as ".../meziantou.analyzer/3.0.340/..." or a file name such as
// "meziantou.analyzer.3.0.340.nupkg"): equal to that package's pin, it is a
// finding, no escape (D-15).
// "Adjacent" means the version literal and a literal that names a pinned
// package (the package id, or that package's dll name) sit in the same
// argument list, the same collection or object initializer, or the same
// interpolated string or string concatenation:
//   a. adjacent and equal to that package's pin: a finding, no escape;
//   b. adjacent and different: a finding, unless the literal is the
//      initializer of a named const (any name);
//   c. not adjacent and equal to ANY pin: a finding, unless the literal is
//      the initializer of a named const, or (#1322) the literal's nearest
//      scope also holds a plain string literal shaped like a dotted NuGet id
//      (an unpinned package: the literal is that package's version) and the
//      file does not name the pinned package whose version it equals;
//   d. anything else: silent.
//
// The const exemption belongs to b and c only: a test-side const must not hide
// a case-(a) pin. For a const initializer the package context is the FILE: a
// file that names the package holds that package's pin, so a const initializer
// that holds that pin is still a finding (case a). A const that holds some
// other pin's value stays exempt (case c).
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class PinnedVersionLiteralAnalyzer : DiagnosticAnalyzer
{
    private const string HelpLink = "https://github.com/sy11a/sy11a_analyzers/blob/master/docs/cases/0002-test-gate/spec.md";

    // The file central package management reads: the nearest one above the
    // project. The package's buildTransitive target finds it with
    // GetPathOfFileAbove and hands it over as an additional file; the analyzer
    // recognizes it by its name.
    public const string PackagesFileName = "Directory.Packages.props";

    private const string RuleDescription =
        "A test that spells the version of a pinned package keeps a copy of the pin: when the pin moves, the test still asserts the old version, and it fails against a version nobody ships. "
        + "Known reach: the rule reads a literal that is a version on its own, and a pinned package's version written as '<id>/<version>' or '<id>.<version>' inside a longer literal; any other version inside a longer literal is out of reach, a version that stands beside no pinned package and equals no pin is not reported, and neither is one that equals a pin but stands beside the dotted id of a package the solution does not pin, in a file that does not name the pinned package. "
        + "Pins read: PackageVersion and GlobalPackageReference items and the VersionOverride of a PackageReference in the solution's Directory.Packages.props, with $(Property) resolved from that file's PropertyGroup. "
        + "Pins not read: imported props files, Condition attributes (every element and property counts), properties set outside that file, and the Update and Remove forms of an item. "
        + "Fix: take the version from the production constant or from Directory.Packages.props.";

    // Two messages, one id: the case-(a) finding names the pin the literal
    // spells, the other cases name a bare literal that has to be named or taken
    // from the production constant. Both descriptors carry the same title,
    // category, severity and description, so the catalog keeps one row for the
    // id whichever of the two it reads.
    private static readonly DiagnosticDescriptor _pinnedVersionRule = new(
        id: "SYT0010",
        title: "Test spells the version of a pinned package as a literal",
        messageFormat: "Test spells the pinned version '{1}' of package '{0}' as a literal. Fix: take the version from the production constant or from Directory.Packages.props.",
        category: "Sy11a.Tests",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: RuleDescription,
        helpLinkUri: HelpLink);

    private static readonly DiagnosticDescriptor _bareVersionRule = new(
        id: "SYT0010",
        title: "Test spells the version of a pinned package as a literal",
        messageFormat: "Test spells version '{1}' of package '{0}' as a bare literal. Fix: name it (a named const) or take the version from the production constant.",
        category: "Sy11a.Tests",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: RuleDescription,
        helpLinkUri: HelpLink);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [_pinnedVersionRule, _bareVersionRule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        TestScope.RegisterCompilationStartAction(context, startContext =>
        {
            ImmutableArray<PinnedPackage> pins = PinsFile.Read(startContext.Options.AdditionalFiles, PackagesFileName, startContext.CancellationToken);
            if (pins.IsEmpty)
            {
                // No Directory.Packages.props: there is no pin to compare a
                // literal with, so the rule stays silent.
                return;
            }

            startContext.RegisterSyntaxTreeAction(treeContext => AnalyzeTree(treeContext, pins));
        });
    }

    private static void AnalyzeTree(SyntaxTreeAnalysisContext context, ImmutableArray<PinnedPackage> pins)
    {
        SyntaxNode root = context.Tree.GetRoot(context.CancellationToken);
        List<TextCandidate> candidates = CollectCandidates(root);
        if (candidates.Count is 0)
        {
            return;
        }

        Dictionary<SyntaxNode, List<PinnedPackage>> packagesByScope = BuildScopeMap(candidates, pins);
        string? fileText = null;

        foreach (TextCandidate candidate in candidates)
        {
            if (!IsVersion(candidate.Text))
            {
                // Not a version on its own: only the `<id>/<ver>` and
                // `<id>.<ver>` forms of a pinned package are reached (D-15);
                // any other version inside a longer literal is out of the
                // rule's reach (case d).
                ReportLongerLiteral(context, candidate, pins);
                continue;
            }

            AnalyzeCandidate(context, candidate, candidates, packagesByScope, pins, ref fileText);
        }
    }

    // A literal that spells `<id>/<ver>` or `<id>.<ver>` for a pinned id with
    // that package's pin, inside a longer text: a finding, no escape.
    private static void ReportLongerLiteral(
        SyntaxTreeAnalysisContext context,
        TextCandidate candidate,
        ImmutableArray<PinnedPackage> pins)
    {
        foreach (PinnedPackage pin in pins)
        {
            if (SpellsIdAndVersion(candidate.Text, pin, '/') || SpellsIdAndVersion(candidate.Text, pin, '.'))
            {
                Report(context, candidate, _pinnedVersionRule, pin.Id, pin.Version);
                return;
            }
        }
    }

    // The id does not continue a longer name before it, and the version does
    // not continue into a longer version after it.
    private static bool SpellsIdAndVersion(string text, PinnedPackage pin, char separator)
    {
        string form = pin.Id + separator + pin.Version;
        int at = text.IndexOf(form, StringComparison.OrdinalIgnoreCase);
        while (at >= 0)
        {
            bool startsAlone = at is 0 || !IsNameCharacter(text[at - 1]);
            if (startsAlone && !ContinuesTheVersion(text, at + form.Length))
            {
                return true;
            }

            at = text.IndexOf(form, at + 1, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    // The characters after a version continue it: a letter, a digit, a dash
    // or a plus (prerelease, build metadata), or a dot followed by a digit.
    private static bool ContinuesTheVersion(string text, int after)
    {
        if (after >= text.Length)
        {
            return false;
        }

        char next = text[after];
        if (next is '.')
        {
            return after + 1 < text.Length && text[after + 1] is >= '0' and <= '9';
        }

        return next is (>= '0' and <= '9') or (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '-' or '+';
    }

    // The decision table for one version literal. The file's text is read when
    // a const initializer needs it, and it comes back so the next candidate
    // does not read it again.
    private static void AnalyzeCandidate(
        SyntaxTreeAnalysisContext context,
        TextCandidate candidate,
        List<TextCandidate> candidates,
        Dictionary<SyntaxNode, List<PinnedPackage>> packagesByScope,
        ImmutableArray<PinnedPackage> pins,
        ref string? fileText)
    {
        List<PinnedPackage> adjacent = AdjacentPackages(candidate, packagesByScope);

        // (a) adjacent and equal to that package's pin: a finding, no escape.
        PinnedPackage? adjacentPin = PinAmong(adjacent, candidate.Text);
        if (adjacentPin is not null)
        {
            Report(context, candidate, _pinnedVersionRule, adjacentPin.Id, candidate.Text);
            return;
        }

        if (IsConstInitializer(candidate.Node))
        {
            ReportConstCandidate(context, candidate, candidates, pins, ref fileText);
            return;
        }

        if (adjacent.Count > 0 && HasDottedNumber(candidate.Text, 2))
        {
            // (b) adjacent and different: a finding. A bare number ("2") or a
            // date ("2026-11-06") is not a version here: it needs a dot.
            Report(context, candidate, _bareVersionRule, adjacent[0].Id, candidate.Text);
            return;
        }

        ReportAnyPinCandidate(context, candidate, candidates, pins, ref fileText);
    }

    // (c) not adjacent and equal to any pin (three-part version): a finding,
    // unless the literal stands beside the id of a package the solution does
    // not pin (#1322): then it is that package's version and shares the pin's
    // number by chance. The escape holds only while the file does not name the
    // pinned package itself: a file that names it is about it, so a made-up id
    // beside the literal does not hide its pin.
    private static void ReportAnyPinCandidate(
        SyntaxTreeAnalysisContext context,
        TextCandidate candidate,
        List<TextCandidate> candidates,
        ImmutableArray<PinnedPackage> pins,
        ref string? fileText)
    {
        PinnedPackage? pinned = HasDottedNumber(candidate.Text, 3) ? PinOf(candidate.Text, pins) : null;
        if (pinned is null)
        {
            // (d) anything else: silent.
            return;
        }

        if (HasUnpinnedIdInReach(candidate, candidates))
        {
            fileText ??= context.Tree.GetText(context.CancellationToken).ToString();
            PinnedPackage? filePin = FilePin(candidate, candidates, fileText, pins);
            if (filePin is null)
            {
                // (c-) another package's version: silent.
                return;
            }

            pinned = filePin;
        }

        Report(context, candidate, _bareVersionRule, pinned.Id, candidate.Text);
    }

    // A package id in reach of a version literal: a plain string literal that
    // is shaped like a dotted NuGet id and sits in the literal's own nearest
    // scope (the one ScopeAncestors yields; a nested tuple or row is its own
    // scope). A pinned id never gets here: it makes the literal adjacent
    // (cases a and b). An interpolated piece, a const or a variable does not
    // count: the escape needs the id spelled beside the version.
    private static bool HasUnpinnedIdInReach(TextCandidate candidate, List<TextCandidate> candidates)
    {
        SyntaxNode? scope = NearestScope(candidate.Node);
        if (scope is null)
        {
            return false;
        }

        foreach (TextCandidate other in candidates)
        {
            if (other.Node is LiteralExpressionSyntax
                && IsDottedPackageId(other.Text)
                && NearestScope(other.Node) == scope)
            {
                return true;
            }
        }

        return false;
    }

    private static SyntaxNode? NearestScope(SyntaxNode node)
    {
        foreach (SyntaxNode scope in ScopeAncestors(node))
        {
            return scope;
        }

        return null;
    }

    // A dotted NuGet id: at most 100 characters (NuGet's limit), a letter
    // first, two or more parts split by dots, each part letters, digits,
    // underscores or dashes. A version never matches (it starts with a
    // digit), nor does a single word such as "dll" or "name".
    private static bool IsDottedPackageId(string text)
    {
        return text.Length is > 0 and <= 100
            && text[0] is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z')
            && text.IndexOf('.') >= 0
            && AreDottedParts(text, allowUnderscore: true);
    }

    // The const exemption covers (b) and (c) only: for a const initializer the
    // package context is the file, so a file that names the package holds that
    // package's pin and the const does not hide it (case a). A const that
    // holds some other pin's value stays exempt (case c).
    private static void ReportConstCandidate(
        SyntaxTreeAnalysisContext context,
        TextCandidate candidate,
        List<TextCandidate> candidates,
        ImmutableArray<PinnedPackage> pins,
        ref string? fileText)
    {
        fileText ??= context.Tree.GetText(context.CancellationToken).ToString();
        PinnedPackage? filePin = FilePin(candidate, candidates, fileText, pins);
        if (filePin is null)
        {
            // The const holds another pin's value: it stays exempt (case c).
            return;
        }

        Report(context, candidate, _pinnedVersionRule, filePin.Id, candidate.Text);
    }

    // The text candidates of the file: the string literals and the text
    // pieces of the interpolated strings. A piece is trimmed: the spaces
    // around a hole belong to the text, not to the name or the version it
    // spells.
    private static List<TextCandidate> CollectCandidates(SyntaxNode root)
    {
        List<TextCandidate> candidates = [];
        foreach (SyntaxNode node in root.DescendantNodes())
        {
            switch (node)
            {
                case LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression):
                    {
                        candidates.Add(new TextCandidate(literal, literal.Token.Value as string ?? string.Empty));
                        break;
                    }

                case InterpolatedStringTextSyntax text:
                    {
                        candidates.Add(new TextCandidate(text, (text.TextToken.Value as string ?? string.Empty).Trim()));
                        break;
                    }
            }
        }

        return candidates;
    }

    // The packages each scope holds: the packages named by the text
    // candidates inside it. A version literal is adjacent to the packages of
    // every scope it sits in.
    private static Dictionary<SyntaxNode, List<PinnedPackage>> BuildScopeMap(
        List<TextCandidate> candidates,
        ImmutableArray<PinnedPackage> pins)
    {
        Dictionary<SyntaxNode, List<PinnedPackage>> map = [];
        foreach (TextCandidate candidate in candidates)
        {
            PinnedPackage? named = PackageNamedBy(candidate.Text, pins);
            if (named is null)
            {
                continue;
            }

            foreach (SyntaxNode scope in ScopeAncestors(candidate.Node))
            {
                AddToScope(map, scope, named);
            }
        }

        return map;
    }

    private static void AddToScope(Dictionary<SyntaxNode, List<PinnedPackage>> map, SyntaxNode scope, PinnedPackage package)
    {
        if (!map.TryGetValue(scope, out List<PinnedPackage>? packages))
        {
            packages = [];
            map[scope] = packages;
        }

        packages.Add(package);
    }

    // The scope a text candidate sits in: the nearest argument list (of a call
    // or of an attribute), tuple, collection or object initializer, or
    // interpolated string or string concatenation around it. Only the nearest
    // one: a statement, a lambda or a member ends the walk, so a package named
    // elsewhere in a large scope does not make every version-shaped literal
    // there adjacent. A concatenation is the whole chain of `+`, so the parts
    // of "id" + "/" + "1.2.3" share one scope.
    private static IEnumerable<SyntaxNode> ScopeAncestors(SyntaxNode node)
    {
        foreach (SyntaxNode ancestor in node.Ancestors())
        {
            if (IsScope(ancestor))
            {
                yield return OutermostConcatenation(ancestor);
                yield break;
            }

            if (EndsTheWalk(ancestor))
            {
                yield break;
            }
        }
    }

    private static bool EndsTheWalk(SyntaxNode node) =>
        node is StatementSyntax or AnonymousFunctionExpressionSyntax or MemberDeclarationSyntax;

    private static SyntaxNode OutermostConcatenation(SyntaxNode scope)
    {
        SyntaxNode current = scope;
        while (current is BinaryExpressionSyntax && current.Parent is BinaryExpressionSyntax parent && parent.IsKind(SyntaxKind.AddExpression))
        {
            current = parent;
        }

        return current;
    }

    private static bool IsScope(SyntaxNode node)
    {
        return node switch
        {
            ArgumentListSyntax => true,
            AttributeArgumentListSyntax => true,
            TupleExpressionSyntax => true,
            InitializerExpressionSyntax => true,
            CollectionExpressionSyntax => true,
            InterpolatedStringExpressionSyntax => true,

            // A `+` that holds a string literal is a string concatenation: the
            // addition of two numbers cannot hold one.
            BinaryExpressionSyntax binary => binary.IsKind(SyntaxKind.AddExpression),
            _ => false,
        };
    }

    // The packages a version literal stands next to: the packages named in the
    // scopes the literal sits in.
    private static List<PinnedPackage> AdjacentPackages(
        TextCandidate candidate,
        Dictionary<SyntaxNode, List<PinnedPackage>> packagesByScope)
    {
        List<PinnedPackage> adjacent = [];
        foreach (SyntaxNode scope in ScopeAncestors(candidate.Node))
        {
            if (!packagesByScope.TryGetValue(scope, out List<PinnedPackage>? packages))
            {
                continue;
            }

            foreach (PinnedPackage package in packages)
            {
                if (!adjacent.Contains(package))
                {
                    adjacent.Add(package);
                }
            }
        }

        return adjacent;
    }

    // The initializer of a named const: a const field or a const local. The
    // name does not matter, only that the literal is a const's initializer.
    private static bool IsConstInitializer(SyntaxNode node)
    {
        for (SyntaxNode? current = node.Parent; current is not null; current = current.Parent)
        {
            if (current is not EqualsValueClauseSyntax equals)
            {
                continue;
            }

            if (equals.Parent is not VariableDeclaratorSyntax declarator)
            {
                return false;
            }

            return declarator.Parent switch
            {
                VariableDeclarationSyntax { Parent: FieldDeclarationSyntax field } => HasConstModifier(field.Modifiers),
                VariableDeclarationSyntax { Parent: LocalDeclarationStatementSyntax local } => HasConstModifier(local.Modifiers),
                _ => false,
            };
        }

        return false;
    }

    private static bool HasConstModifier(SyntaxTokenList modifiers)
    {
        foreach (SyntaxToken modifier in modifiers)
        {
            if (modifier.IsKind(SyntaxKind.ConstKeyword))
            {
                return true;
            }
        }

        return false;
    }

    // The package whose pin the const holds, when the file names that
    // package: the file is the package context of a const initializer, so a
    // test-side const cannot hide the pin of a package the file is about.
    private static PinnedPackage? FilePin(
        TextCandidate candidate,
        List<TextCandidate> candidates,
        string fileText,
        ImmutableArray<PinnedPackage> pins)
    {
        foreach (PinnedPackage pin in pins)
        {
            if (string.Equals(pin.Version, candidate.Text, StringComparison.Ordinal) && FileNames(candidates, fileText, pin))
            {
                return pin;
            }
        }

        return null;
    }

    // The file names the package when the package id or its dll name stands in
    // the file: a literal that is the name, or the name outside the literals
    // (a comment). A name inside a longer literal does not: the rule reads
    // literals, and a name inside a longer one is out of its reach.
    private static bool FileNames(List<TextCandidate> candidates, string fileText, PinnedPackage pin)
    {
        foreach (TextCandidate candidate in candidates)
        {
            if (IsName(candidate.Text, pin))
            {
                return true;
            }
        }

        if (StandsOutsideLiterals(candidates, fileText, pin.Id))
        {
            return true;
        }

        return StandsOutsideLiterals(candidates, fileText, pin.DllName);
    }

    private static bool StandsOutsideLiterals(List<TextCandidate> candidates, string fileText, string name)
    {
        int at = fileText.IndexOf(name, StringComparison.OrdinalIgnoreCase);
        while (at >= 0)
        {
            if (!InsideLiteral(candidates, at) && StandsAlone(fileText, at, name.Length))
            {
                return true;
            }

            at = fileText.IndexOf(name, at + 1, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    // The name stands on its own: the characters around it do not continue it
    // into another name ("Microsoft.Build" is not named by a file that writes
    // "Microsoft.Build.Framework").
    private static bool StandsAlone(string fileText, int at, int length)
    {
        if (at > 0 && IsNameCharacter(fileText[at - 1]))
        {
            return false;
        }

        int after = at + length;
        return after >= fileText.Length || !IsNameCharacter(fileText[after]);
    }

    private static bool IsNameCharacter(char character) =>
        character is (>= '0' and <= '9') or (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '.' or '_' or '-';

    private static bool InsideLiteral(List<TextCandidate> candidates, int position)
    {
        foreach (TextCandidate candidate in candidates)
        {
            if (candidate.Span.Contains(position))
            {
                return true;
            }
        }

        return false;
    }

    // The literal names the package: the package id or the package's dll
    // name, compared the way NuGet compares ids.
    private static bool IsName(string text, PinnedPackage pin)
    {
        return string.Equals(text, pin.Id, StringComparison.OrdinalIgnoreCase)
            || string.Equals(text, pin.DllName, StringComparison.OrdinalIgnoreCase);
    }

    private static PinnedPackage? PinOf(string value, ImmutableArray<PinnedPackage> pins)
    {
        foreach (PinnedPackage pin in pins)
        {
            if (string.Equals(pin.Version, value, StringComparison.Ordinal))
            {
                return pin;
            }
        }

        return null;
    }

    private static PinnedPackage? PinAmong(List<PinnedPackage> packages, string value)
    {
        foreach (PinnedPackage package in packages)
        {
            if (string.Equals(package.Version, value, StringComparison.Ordinal))
            {
                return package;
            }
        }

        return null;
    }

    private static PinnedPackage? PackageNamedBy(string text, ImmutableArray<PinnedPackage> pins)
    {
        foreach (PinnedPackage pin in pins)
        {
            if (IsName(text, pin))
            {
                return pin;
            }
        }

        return null;
    }

    // The numeric part of the text (before a prerelease or build metadata) has
    // at least this many dot-separated numbers.
    private static bool HasDottedNumber(string text, int parts)
    {
        int end = text.IndexOfAny(['-', '+']);
        string numeric = end < 0 ? text : text.Substring(0, end);
        return numeric.Split('.').Length >= parts;
    }

    // A version under NuGet's rules: major[.minor[.patch[.revision]]] with an
    // optional prerelease and an optional build metadata. The whole text must
    // be the version.
    private static bool IsVersion(string text)
    {
        if (text.Length is 0)
        {
            return false;
        }

        string version = text;
        int plus = version.IndexOf('+');
        if (plus >= 0)
        {
            if (!AreIdentifiers(version.Substring(plus + 1)))
            {
                return false;
            }

            version = version.Substring(0, plus);
        }

        int dash = version.IndexOf('-');
        if (dash >= 0)
        {
            if (!AreIdentifiers(version.Substring(dash + 1)))
            {
                return false;
            }

            version = version.Substring(0, dash);
        }

        return IsNumericVersion(version);
    }

    // The numeric part of a version: one to four numbers, no leading zero.
    private static bool IsNumericVersion(string version)
    {
        string[] parts = version.Split('.');
        if (parts.Length is 0 or > 4)
        {
            return false;
        }

        foreach (string part in parts)
        {
            if (!IsNumericPart(part))
            {
                return false;
            }
        }

        return true;
    }

    // The dot-separated identifiers of a prerelease or of a build metadata:
    // letters, digits and dashes, every part non-empty.
    private static bool AreIdentifiers(string text) => AreDottedParts(text, allowUnderscore: false);

    // Non-empty parts split by dots, each part letters, digits and dashes, and
    // underscores when allowed (a NuGet id allows them, a version does not).
    private static bool AreDottedParts(string text, bool allowUnderscore)
    {
        if (text.Length is 0)
        {
            return false;
        }

        foreach (string part in text.Split('.'))
        {
            if (part.Length is 0)
            {
                return false;
            }

            foreach (char character in part)
            {
                bool allowed = character is (>= '0' and <= '9') or (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '-'
                    || (allowUnderscore && character is '_');
                if (!allowed)
                {
                    return false;
                }
            }
        }

        return true;
    }

    // A numeric part: digits only, and no leading zero unless the part is
    // "0" itself (NuGet's rule).
    private static bool IsNumericPart(string part)
    {
        if (part.Length is 0)
        {
            return false;
        }

        if (part.Length > 1 && part[0] is '0')
        {
            return false;
        }

        foreach (char character in part)
        {
            if (character is not (>= '0' and <= '9'))
            {
                return false;
            }
        }

        return true;
    }

    private static void Report(
        SyntaxTreeAnalysisContext context,
        TextCandidate candidate,
        DiagnosticDescriptor rule,
        string packageId,
        string value) => context.ReportDiagnostic(Diagnostic.Create(rule, candidate.Node.GetLocation(), packageId, value));

    // One text candidate of the file: a string literal or a piece of an
    // interpolated string.
    private sealed class TextCandidate
    {
        public TextCandidate(SyntaxNode node, string text)
        {
            Node = node;
            Text = text;
            Span = node.Span;
        }

        public SyntaxNode Node { get; }

        public string Text { get; }

        public TextSpan Span { get; }
    }
}
