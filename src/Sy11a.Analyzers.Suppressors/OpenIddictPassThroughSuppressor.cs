using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Sy11a.Analyzers.Suppressors;

/// <summary>
/// Suppresses CA5391 on OpenIddict server pass-through endpoints (authorize,
/// token exchange, userinfo): the OIDC protocol requires cross-site or
/// back-channel posts, and PKCE, client authentication or a bearer token
/// protects them instead of an antiforgery token.
/// The match (GetOpenIddictServerRequest, or AuthenticateAsync with the
/// OpenIddict default scheme) looks only at the endpoint method's own body,
/// and the method is a pass-through when it matches and does not refuse;
/// the sign-out refusal and its documented limits are described on
/// SignOutRefusal. Every type is resolved by metadata name and bound to its
/// real assembly by name and public-key token, and the match is on symbols
/// only, never on a name or a path.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class OpenIddictPassThroughSuppressor : PolicySuppressor<MethodDeclarationSyntax>
{
    private const string IgnoreAntiforgeryTokenAssemblyName = "Microsoft.AspNetCore.Mvc.ViewFeatures";
    private const string OpenIddictServerAspNetCoreAssemblyName = "OpenIddict.Server.AspNetCore";
    private const string AuthenticationAbstractionsAssemblyName = "Microsoft.AspNetCore.Authentication.Abstractions";
    private const string MvcCoreAssemblyName = "Microsoft.AspNetCore.Mvc.Core";
    private const string HttpResultsAssemblyName = "Microsoft.AspNetCore.Http.Results";
    private const string IdentityAssemblyName = "Microsoft.AspNetCore.Identity";
    private const string MicrosoftAspNetCorePublicKeyToken = "adb9793829ddae60";
    private const string OpenIddictPublicKeyToken = "35a561290d20de2f";

    private static readonly SuppressionDescriptor _rule = new(
        id: "SYS0003",
        suppressedDiagnosticId: "CA5391",
        justification: "OpenIddict pass-through endpoints (authorize, token, userinfo) must accept cross-site posts and are protected by PKCE, client authentication or a bearer token, not an antiforgery token; see Sy11a.Analyzers decision 0005");

    /// <summary>
    /// Creates the SYS0003 suppressor.
    /// </summary>
    public OpenIddictPassThroughSuppressor()
        : base(_rule)
    {
    }

    private protected override Func<SuppressionCandidate<MethodDeclarationSyntax>, bool>? CreateFilter(SuppressionAnalysisContext context)
    {
        OpenIddictTypes types = ResolveTypes(context.Compilation);
        if (!types.Usable)
        {
            return null;
        }

        return candidate => candidate.Model.GetDeclaredSymbol(candidate.Node, context.CancellationToken) is { } method
            && SuppressorDiagnostics.HasAttribute(method, types.IgnoreAntiforgeryToken)
            && IsOpenIddictPassThrough(candidate.Node, candidate.Model, types, tree => context.GetSemanticModel(tree), context.CancellationToken);
    }

    private static OpenIddictTypes ResolveTypes(Compilation compilation)
    {
        INamedTypeSymbol? controllerBase = Resolve(compilation, "Microsoft.AspNetCore.Mvc.ControllerBase", MvcCoreAssemblyName, MicrosoftAspNetCorePublicKeyToken);
        INamedTypeSymbol? extensions = Resolve(compilation, "Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions", AuthenticationAbstractionsAssemblyName, MicrosoftAspNetCorePublicKeyToken);
        return new OpenIddictTypes(
            Resolve(compilation, "Microsoft.AspNetCore.Mvc.IgnoreAntiforgeryTokenAttribute", IgnoreAntiforgeryTokenAssemblyName, MicrosoftAspNetCorePublicKeyToken),
            Resolve(compilation, "Microsoft.AspNetCore.OpenIddictServerAspNetCoreHelpers", OpenIddictServerAspNetCoreAssemblyName, OpenIddictPublicKeyToken),
            Resolve(compilation, "OpenIddict.Server.AspNetCore.OpenIddictServerAspNetCoreDefaults", OpenIddictServerAspNetCoreAssemblyName, OpenIddictPublicKeyToken),
            extensions,
            controllerBase,
            new SignOutRefusal.Types(
                controllerBase,
                extensions,
                Resolve(compilation, "Microsoft.AspNetCore.Mvc.SignOutResult", MvcCoreAssemblyName, MicrosoftAspNetCorePublicKeyToken),
                Resolve(compilation, "Microsoft.AspNetCore.Http.HttpResults.SignOutHttpResult", HttpResultsAssemblyName, MicrosoftAspNetCorePublicKeyToken),
                Resolve(compilation, "Microsoft.AspNetCore.Http.Results", HttpResultsAssemblyName, MicrosoftAspNetCorePublicKeyToken),
                Resolve(compilation, "Microsoft.AspNetCore.Authentication.IAuthenticationService", AuthenticationAbstractionsAssemblyName, MicrosoftAspNetCorePublicKeyToken),
                Resolve(compilation, "Microsoft.AspNetCore.Identity.SignInManager`1", IdentityAssemblyName, MicrosoftAspNetCorePublicKeyToken),
                compilation.GetTypeByMetadataName("System.Threading.Tasks.Task`1"),
                compilation.GetTypeByMetadataName("System.Threading.Tasks.ValueTask`1")));
    }

    // Only a metadata type from the pinned assembly counts; a same-named
    // type defined in the analyzed compilation or in a stand-in assembly
    // with a different public-key token never matches.
    private static INamedTypeSymbol? Resolve(Compilation compilation, string metadataName, string assemblyName, string publicKeyToken)
    {
        INamedTypeSymbol? type = SuppressorDiagnostics.ForeignType(compilation, metadataName);
        if (type is null
            || !string.Equals(type.ContainingAssembly.Name, assemblyName, StringComparison.Ordinal))
        {
            return null;
        }

        ImmutableArray<byte> token = type.ContainingAssembly.Identity.PublicKeyToken;
        return !token.IsEmpty && string.Equals(ToHexLower(token), publicKeyToken, StringComparison.Ordinal)
            ? type
            : null;
    }

    private static string ToHexLower(ImmutableArray<byte> bytes)
    {
        StringBuilder builder = new(bytes.Length * 2);
        foreach (byte b in bytes)
        {
            builder.Append(b.ToString("x2", CultureInfo.InvariantCulture));
        }
        return builder.ToString();
    }

    private static bool IsOpenIddictPassThrough(
        MethodDeclarationSyntax declaration,
        SemanticModel model,
        OpenIddictTypes types,
        Func<SyntaxTree, SemanticModel> getSemanticModel,
        CancellationToken cancellationToken)
    {
        return (Matches(declaration.Body, model, types, cancellationToken)
                || Matches(declaration.ExpressionBody, model, types, cancellationToken))
            && !SignOutRefusal.Refuses(declaration, model, types.Refusal, getSemanticModel, cancellationToken);
    }

    // Walks only the method's own body for the match: no callees, no
    // attribute list. The refusal is SignOutRefusal's job.
    private static bool Matches(SyntaxNode? body, SemanticModel model, OpenIddictTypes types, CancellationToken cancellationToken)
    {
        if (body is null)
        {
            return false;
        }

        bool matched = false;
        foreach (SyntaxNode node in body.DescendantNodes())
        {
            if (node is not InvocationExpressionSyntax invocation)
            {
                continue;
            }

            if (model.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol method)
            {
                continue;
            }

            method = method.ReducedFrom ?? method;

            matched |= IsGetOpenIddictServerRequestCall(method, types.Helpers)
                || IsAuthenticateAsyncWithSchemeCall(model, invocation, method, types.Extensions, types.Defaults, cancellationToken);
        }
        return matched;
    }

    private static bool IsGetOpenIddictServerRequestCall(IMethodSymbol method, INamedTypeSymbol? helpers)
    {
        if (helpers is null)
        {
            return false;
        }

        return method.Name is "GetOpenIddictServerRequest"
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, helpers);
    }

    // The default scheme counts only as an AuthenticateAsync argument.
    private static bool IsAuthenticateAsyncWithSchemeCall(
        SemanticModel model,
        InvocationExpressionSyntax invocation,
        IMethodSymbol method,
        INamedTypeSymbol? extensions,
        INamedTypeSymbol? defaults,
        CancellationToken cancellationToken)
    {
        if (defaults is null)
        {
            return false;
        }

        if (method.Name is not "AuthenticateAsync"
            || !SymbolEqualityComparer.Default.Equals(method.ContainingType, extensions))
        {
            return false;
        }

        foreach (ArgumentSyntax argument in invocation.ArgumentList.Arguments)
        {
            if (IsAuthenticationSchemeReference(model, argument.Expression, defaults, cancellationToken))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsAuthenticationSchemeReference(
        SemanticModel model, SyntaxNode node, INamedTypeSymbol defaults, CancellationToken cancellationToken)
    {
        if (model.GetSymbolInfo(node, cancellationToken).Symbol is not IFieldSymbol { Name: "AuthenticationScheme" } field)
        {
            return false;
        }

        return SymbolEqualityComparer.Default.Equals(field.ContainingType, defaults);
    }

    private readonly struct OpenIddictTypes
    {
        public OpenIddictTypes(
            INamedTypeSymbol? ignoreAntiforgeryToken,
            INamedTypeSymbol? helpers,
            INamedTypeSymbol? defaults,
            INamedTypeSymbol? extensions,
            INamedTypeSymbol? controllerBase,
            SignOutRefusal.Types refusal)
        {
            IgnoreAntiforgeryToken = ignoreAntiforgeryToken;
            Helpers = helpers;
            Defaults = defaults;
            Extensions = extensions;
            ControllerBase = controllerBase;
            Refusal = refusal;
        }

        public INamedTypeSymbol? IgnoreAntiforgeryToken { get; }

        public INamedTypeSymbol? Helpers { get; }

        public INamedTypeSymbol? Defaults { get; }

        public INamedTypeSymbol? Extensions { get; }

        public INamedTypeSymbol? ControllerBase { get; }

        public SignOutRefusal.Types Refusal { get; }

        public bool Usable
        {
            get
            {
                return IgnoreAntiforgeryToken is not null
                    && ControllerBase is not null
                    && Extensions is not null
                    && Refusal.SignOutResult is not null
                    && (Helpers is not null || (Defaults is not null && Extensions is not null));
            }
        }
    }
}
