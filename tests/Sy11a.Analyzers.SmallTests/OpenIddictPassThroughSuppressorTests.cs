using System.Globalization;
using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Sy11a.Analyzers.Suppressors;
using Xunit;

namespace Sy11a.Analyzers.SmallTests;

/// <summary>
/// SYS0003 in process: which CA5391 findings <see cref="OpenIddictPassThroughSuppressor"/> suppresses. A stand-in
/// analyzer reports the finding, so the cases need no NetAnalyzers, in one of two modes. On the method name it reports
/// on the name of every method that carries <c>[HttpPost]</c> or <c>[IgnoreAntiforgeryToken]</c>: the place where
/// CA5391 reports, and the mode that gives the cases without the method attribute a finding too. On the attribute it
/// reports on every <c>[IgnoreAntiforgeryToken]</c>, an extra that shows the suppressor maps a finding inside the
/// method's attribute list to its method as well. The message of each finding is the name of the member it belongs to. The ASP.NET Core and OpenIddict types are stand-ins
/// compiled into in-memory reference assemblies that carry the real assembly names: the suppressor binds each type to
/// its assembly and takes it from metadata only.
/// </summary>
public sealed class OpenIddictPassThroughSuppressorTests
{
    private const string Ca5391 = "CA5391";

    private const string ViewFeatures = "Microsoft.AspNetCore.Mvc.ViewFeatures";

    private const string MvcCore = "Microsoft.AspNetCore.Mvc.Core";

    private const string AuthenticationAbstractions = "Microsoft.AspNetCore.Authentication.Abstractions";

    private const string OpenIddictServer = "OpenIddict.Server.AspNetCore";

    private const string HttpResults = "Microsoft.AspNetCore.Http.Results";

    private const string IdentityAssembly = "Microsoft.AspNetCore.Identity";

    // The public key of the Microsoft.AspNetCore.* assemblies (token adb9793829ddae60), read from
    // Microsoft.AspNetCore.App.Ref 10.0.6, ref/net10.0/Microsoft.AspNetCore.Mvc.Core.dll.
    private const string MicrosoftPublicKey =
        "0024000004800000940000000602000000240000525341310004000001000100f33a29044fa9d740c9b3213a93e57c84b472c84e0b8a0e1ae48e67a9f8f6de9d5f7f3d52ac23e48ac51801f1dc950abe901da34d2a9e3baadb141a17c77ef3c565dd5ee5054b91cf63bb3c6ab83f72ab3aafe93d0fc3c2348b764fafb0b1c0733de51459aeab46580384bf9d74c4e28164b7cde247f891ba07891c9d872ad2bb";

    // The public key of OpenIddict.Server.AspNetCore (token 35a561290d20de2f), read from the 5.4.0 package,
    // lib/net8.0/OpenIddict.Server.AspNetCore.dll.
    private const string OpenIddictPublicKey =
        "0024000004800000140200000602000000240000525341310010000001000100613f2880fc9f71b5e8f968801c1a4923e1df760bd3f9d2d752f83c01cabc4853e7f32bba18e9e88ca1285d96655008148d60c43d28d82a292c6bf0c8a761fd5d345e45ec1c044b6eeca140593779e6c9e8b59eb1b1cc905dc81e559a9fdf24c77d333c53cc8c7f2d46a6df3a74c426e4afc97bab4117a87a882552c8f41e9f4757bb40a1255cf720f85ce50bac763a6104b03d6927ef05f5dcc316450eda528eae7f003af8c6463daa9505fae121d0c8294eb927995a4dd96b9397c16a479c865322af27c0f1b493a5dc03305bd5d46ac376de620cb050b40f9fb1cbb0a2004242ad30aff30e203fb68a104eed90d80def2e04f1c73e01937d9f1359108904d13d5226ac717880f51070066252ceb0b0acdb6705fb76515f3cebb2fc497572ab3c66718fbdb1306f39125a6cb6f40006db495a21a61b5273ddcbc83e983a2e59b04ebbcde41aad46ff4292080b1ede89878ac95b26d68227cd6077994b397255e91b09d25de64f0f7cf58cd3f96460561056eaf48ff1fb1d9f6faa3741bc756b930d761dfe0bde2d8d4c79351888688dd2d0c2939b8e0619a3f668816fbbab070c3139e3f3a5b2961f7d99f2af95fde9c52958644e575a3d0f2a1de8d5fef0b8c9766b415e7566eaba2ad0c775089c1f5148008509700fcebdd001f1b36a1db83be5b2b66c18342d3230e5f995f1283335dbee7388aa3584206fba97112775af";

    // The stand-in assemblies in reference order: a later one may use the types of an earlier one.
    private static readonly (string Name, string Source)[] _stubAssemblies =
    [
        ("Microsoft.AspNetCore.Http.Abstractions", "namespace Microsoft.AspNetCore.Http { public abstract class HttpContext { } public interface IResult { } }"),
        (AuthenticationAbstractions, """
            namespace Microsoft.AspNetCore.Authentication
            {
                using System.Threading.Tasks;
                using Microsoft.AspNetCore.Http;
                public class AuthenticationProperties { public string RedirectUri { get; set; } }
                public class AuthenticateResult { }
                public interface IAuthenticationService
                {
                    Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string scheme);
                    Task SignOutAsync(HttpContext context, string scheme, AuthenticationProperties properties);
                }
                public static class AuthenticationHttpContextExtensions
                {
                    public static Task<AuthenticateResult> AuthenticateAsync(this HttpContext context, string scheme) => Task.FromResult(new AuthenticateResult());
                    public static Task SignOutAsync(this HttpContext context) => Task.CompletedTask;
                    public static Task SignOutAsync(this HttpContext context, string scheme) => Task.CompletedTask;
                    public static Task SignOutAsync(this HttpContext context, string scheme, AuthenticationProperties properties) => Task.CompletedTask;
                }
            }
            """),
        (HttpResults, """
            namespace Microsoft.AspNetCore.Http.HttpResults
            {
                public sealed class SignOutHttpResult : Microsoft.AspNetCore.Http.IResult { }
            }
            namespace Microsoft.AspNetCore.Http
            {
                using System.Collections.Generic;
                using Microsoft.AspNetCore.Authentication;
                public static class Results
                {
                    public static IResult SignOut(AuthenticationProperties properties = null, IList<string> authenticationSchemes = null) => null;
                }
                public static class TypedResults
                {
                    public static HttpResults.SignOutHttpResult SignOut(AuthenticationProperties properties = null, IList<string> authenticationSchemes = null) => null;
                }
            }
            """),
        (MvcCore, """
            namespace Microsoft.AspNetCore.Mvc
            {
                using Microsoft.AspNetCore.Authentication;
                using Microsoft.AspNetCore.Http;
                public interface IActionResult { }
                public class SignOutResult : IActionResult
                {
                    public SignOutResult() { }
                    public SignOutResult(string authenticationScheme) { }
                    public SignOutResult(AuthenticationProperties properties, params string[] authenticationSchemes) { }
                }
                [System.AttributeUsage(System.AttributeTargets.Method)]
                public sealed class HttpPostAttribute : System.Attribute { }
                public abstract class ControllerBase
                {
                    public HttpContext HttpContext => null;
                    public IActionResult Ok() => null;
                    public IActionResult RedirectToAction(string actionName) => null;
                    public IActionResult Challenge(AuthenticationProperties properties, params string[] authenticationSchemes) => null;
                    public IActionResult SignIn(object principal, string authenticationScheme) => null;
                    public virtual IActionResult SignOut() => null;
                    public virtual IActionResult SignOut(params string[] authenticationSchemes) => null;
                    public virtual IActionResult SignOut(AuthenticationProperties properties, params string[] authenticationSchemes) => null;
                }
            }
            """),
        (ViewFeatures, """
            namespace Microsoft.AspNetCore.Mvc
            {
                [System.AttributeUsage(System.AttributeTargets.Class | System.AttributeTargets.Method)]
                public sealed class IgnoreAntiforgeryTokenAttribute : System.Attribute { }
                public abstract class Controller : ControllerBase { }
            }
            """),
        ("OpenIddict.Abstractions", "namespace OpenIddict.Abstractions { public sealed class OpenIddictRequest { } }"),
        (OpenIddictServer, """
            namespace Microsoft.AspNetCore
            {
                public static class OpenIddictServerAspNetCoreHelpers
                {
                    public static OpenIddict.Abstractions.OpenIddictRequest GetOpenIddictServerRequest(this Microsoft.AspNetCore.Http.HttpContext context) => null;
                }
            }
            namespace OpenIddict.Server.AspNetCore
            {
                public static class OpenIddictServerAspNetCoreDefaults { public const string AuthenticationScheme = "OpenIddict.Server.AspNetCore"; }
            }
            """),
        (IdentityAssembly, """
            namespace Microsoft.AspNetCore.Identity
            {
                public class SignInManager<TUser> where TUser : class
                {
                    public virtual System.Threading.Tasks.Task SignOutAsync() => System.Threading.Tasks.Task.CompletedTask;
                }
            }
            """),
    ];

    // Same-named types in another namespace, declared in the analyzed compilation itself.
    private const string Lookalikes = """
        namespace Other
        {
            public static class OpenIddictServerAspNetCoreHelpers
            {
                public static OpenIddict.Abstractions.OpenIddictRequest GetOpenIddictServerRequest(this Microsoft.AspNetCore.Http.HttpContext context) => null;
            }
            public static class OpenIddictServerAspNetCoreDefaults { public const string AuthenticationScheme = "Other"; }
        }

        """;

    // The OpenIddict server types declared in the consumer's own source, under their real namespaces.
    private const string SourceOpenIddictServer = """
        namespace Microsoft.AspNetCore
        {
            public static class OpenIddictServerAspNetCoreHelpers
            {
                public static OpenIddict.Abstractions.OpenIddictRequest GetOpenIddictServerRequest(this Microsoft.AspNetCore.Http.HttpContext context) => null;
            }
        }
        namespace OpenIddict.Server.AspNetCore
        {
            public static class OpenIddictServerAspNetCoreDefaults { public const string AuthenticationScheme = "OpenIddict.Server.AspNetCore"; }
        }

        """;

    // The OpenIddict.Server.AspNetCore assembly with the helpers at a wrong name: in the namespace of the defaults.
    private const string OldNameOpenIddictServer = """
        namespace OpenIddict.Server.AspNetCore
        {
            public static class OpenIddictServerAspNetCoreHelpers
            {
                public static OpenIddict.Abstractions.OpenIddictRequest GetOpenIddictServerRequest(this Microsoft.AspNetCore.Http.HttpContext context) => null;
            }
            public static class OpenIddictServerAspNetCoreDefaults { public const string AuthenticationScheme = "OpenIddict.Server.AspNetCore"; }
        }
        """;

    private const string OldNameHelperShape = """
        using OpenIddict.Server.AspNetCore;
        public sealed class OldNameController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public IActionResult OldNameAuthorize()
            {
                _ = HttpContext.GetOpenIddictServerRequest();
                return Ok();
            }
        }
        """;

    // The declarations of a case go into this namespace; they may open with their own using directives.
    private const string AppPrefix = """
        namespace App
        {
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Authentication;
            using Microsoft.AspNetCore.Mvc;

        """;

    // The pass-through authorize shape: the request helper, a cookie AuthenticateAsync and SignIn.
    private const string AuthorizeShape = """
        using Microsoft.AspNetCore;
        using OpenIddict.Server.AspNetCore;
        public sealed class AuthorizationController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public async Task<IActionResult> AuthorizeAsync()
            {
                var request = HttpContext.GetOpenIddictServerRequest() ?? throw new System.InvalidOperationException("no request");
                AuthenticateResult result = await HttpContext.AuthenticateAsync("Identity.Application");
                return result is null ? Ok() : SignIn(request, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            }
        }
        """;

    // The pass-through exchange shape: the request helper, AuthenticateAsync with the server scheme and SignIn.
    private const string ExchangeShape = """
        using Microsoft.AspNetCore;
        using OpenIddict.Server.AspNetCore;
        public sealed class ExchangeController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public async Task<IActionResult> ExchangeAsync()
            {
                var request = HttpContext.GetOpenIddictServerRequest() ?? throw new System.InvalidOperationException("no request");
                AuthenticateResult result = await HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
                return result is null ? Ok() : SignIn(request, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            }
        }
        """;

    // The pass-through userinfo shape: AuthenticateAsync with the server scheme only.
    private const string UserinfoShape = """
        using OpenIddict.Server.AspNetCore;
        public sealed class UserinfoController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public async Task<IActionResult> UserinfoAsync()
            {
                AuthenticateResult result = await HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
                return result is null ? null : Ok();
            }
        }
        """;

    private const string ExpressionBodiedShape = """
        using OpenIddict.Server.AspNetCore;
        public sealed class ExpressionController : ControllerBase
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public Task<AuthenticateResult> IntrospectAsync() => HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }
        """;

    private const string StaticHelperShape = """
        public sealed class StaticFormController : ControllerBase
        {
            [HttpPost]
            [Microsoft.AspNetCore.Mvc.IgnoreAntiforgeryTokenAttribute]
            public IActionResult Token()
            {
                _ = Microsoft.AspNetCore.OpenIddictServerAspNetCoreHelpers.GetOpenIddictServerRequest(HttpContext);
                return Ok();
            }
        }
        """;

    private const string NoOpenIddictShape = """
        public sealed class SaveController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public IActionResult Save() => Ok();
        }
        """;

    private const string NoAttributeShape = """
        using Microsoft.AspNetCore;
        using OpenIddict.Server.AspNetCore;
        public sealed class NoAttributeController : Controller
        {
            [HttpPost]
            public IActionResult Authorize()
            {
                _ = HttpContext.GetOpenIddictServerRequest();
                return Ok();
            }
        }
        """;

    private const string ClassLevelShape = """
        using Microsoft.AspNetCore;
        using OpenIddict.Server.AspNetCore;
        [IgnoreAntiforgeryToken]
        public sealed class ClassLevelController : Controller
        {
            [HttpPost]
            public IActionResult ClassAuthorize()
            {
                _ = HttpContext.GetOpenIddictServerRequest();
                return Ok();
            }
        }
        """;

    private const string OtherHelperShape = """
        using Other;
        public sealed class OtherHelperController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public IActionResult OtherAuthorize()
            {
                _ = HttpContext.GetOpenIddictServerRequest();
                return Ok();
            }
        }
        """;

    private const string OtherSchemeShape = """
        public sealed class OtherSchemeController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public Task<AuthenticateResult> OtherUserinfoAsync() => HttpContext.AuthenticateAsync(Other.OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }
        """;

    private const string BareSchemeShape = """
        using OpenIddict.Server.AspNetCore;
        public sealed class BareSchemeController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public IActionResult Bare()
            {
                _ = OpenIddictServerAspNetCoreDefaults.AuthenticationScheme;
                return Ok();
            }
        }
        """;

    private const string NameofSchemeShape = """
        using OpenIddict.Server.AspNetCore;
        public sealed class NameofSchemeController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public IActionResult Named()
            {
                _ = nameof(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
                return Ok();
            }
        }
        """;

    private const string NameofArgumentShape = """
        using OpenIddict.Server.AspNetCore;
        public sealed class NameofArgumentController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public Task<AuthenticateResult> NamedArgumentAsync() => HttpContext.AuthenticateAsync(nameof(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme));
        }
        """;

    private const string SignInSchemeShape = """
        using OpenIddict.Server.AspNetCore;
        public sealed class SignInSchemeController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public IActionResult SignInOnly() => SignIn(new object(), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }
        """;

    private const string InlineLogoutShape = """
        using OpenIddict.Server.AspNetCore;
        public sealed class InlineLogoutController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public IActionResult LogoutPost() => SignOut(new AuthenticationProperties(), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }
        """;

    private const string SignOutWithHelperShape = """
        using Microsoft.AspNetCore;
        using OpenIddict.Server.AspNetCore;
        public sealed class SignOutController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public IActionResult EndSession()
            {
                _ = HttpContext.GetOpenIddictServerRequest();
                return SignOut();
            }
        }
        """;

    private const string SignOutAsyncShape = """
        using Microsoft.AspNetCore;
        using OpenIddict.Server.AspNetCore;
        public sealed class SignOutAsyncController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public async Task<IActionResult> LogoutAsync()
            {
                _ = HttpContext.GetOpenIddictServerRequest();
                await HttpContext.SignOutAsync("Identity.Application");
                return Ok();
            }
        }
        """;

    private const string UserinfoWithSignOutAsyncShape = """
        using OpenIddict.Server.AspNetCore;
        public sealed class UserinfoSignOutController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public async Task<IActionResult> UserinfoSignOutAsync()
            {
                AuthenticateResult result = await HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
                await HttpContext.SignOutAsync();
                return result is null ? null : Ok();
            }
        }
        """;

    private const string SignOutResultShape = """
        using OpenIddict.Server.AspNetCore;
        public sealed class SignOutResultController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public async Task<IActionResult> EndSessionResultAsync()
            {
                AuthenticateResult result = await HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
                return result is null ? Ok() : new SignOutResult(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            }
        }
        """;

    private const string DerivedSignOutResultShape = """
        using OpenIddict.Server.AspNetCore;
        public sealed class ServerSignOutResult : SignOutResult
        {
            public ServerSignOutResult(string authenticationScheme) : base(authenticationScheme) { }
        }
        public sealed class DerivedSignOutController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public async Task<IActionResult> EndSessionDerivedAsync()
            {
                AuthenticateResult result = await HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
                return result is null ? Ok() : new ServerSignOutResult(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            }
        }
        """;

    // The helper call next to a SignOut with properties and the server scheme.
    private const string SignOutWithPropertiesShape = """
        using Microsoft.AspNetCore;
        using OpenIddict.Server.AspNetCore;
        public sealed class SignOutWithPropertiesController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public async Task<IActionResult> EndSessionWithPropertiesAsync()
            {
                var request = HttpContext.GetOpenIddictServerRequest() ?? throw new System.InvalidOperationException("no request");
                await Task.Yield();
                return request is null ? Ok() : SignOut(new AuthenticationProperties(), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            }
        }
        """;

    private const string TargetTypedSignOutResultShape = """
        using OpenIddict.Server.AspNetCore;
        public sealed class TargetTypedController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public async Task<IActionResult> EndSessionTargetTypedAsync()
            {
                AuthenticateResult result = await HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
                SignOutResult signOut = new(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
                return result is null ? Ok() : signOut;
            }
        }
        """;

    // A controller that overrides SignOut and calls its own override.
    private const string OverriddenSignOutShape = """
        using OpenIddict.Server.AspNetCore;
        public sealed class OverriddenSignOutController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public async Task<IActionResult> EndSessionOverrideAsync()
            {
                AuthenticateResult result = await HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
                return result is null ? Ok() : SignOut(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            }

            public override IActionResult SignOut(params string[] authenticationSchemes) => base.SignOut(authenticationSchemes);
        }
        """;

    // The ViewFeatures stand-in without Controller, for a reference set that leaves Mvc.Core out.
    private const string AttributeOnlyViewFeatures = """
        namespace Microsoft.AspNetCore.Mvc
        {
            [System.AttributeUsage(System.AttributeTargets.Class | System.AttributeTargets.Method)]
            public sealed class IgnoreAntiforgeryTokenAttribute : System.Attribute { }
        }
        """;

    // The Mvc.Core types declared in the consumer's own source, under their real namespace.
    private const string SourceMvcCore = """
        namespace Microsoft.AspNetCore.Mvc
        {
            public interface IActionResult { }
            public class SignOutResult : IActionResult { }
            [System.AttributeUsage(System.AttributeTargets.Method)]
            public sealed class HttpPostAttribute : System.Attribute { }
            public abstract class ControllerBase
            {
                public Microsoft.AspNetCore.Http.HttpContext HttpContext => null;
                public IActionResult Ok() => null;
                public IActionResult SignIn(object principal, string authenticationScheme) => null;
            }
            public abstract class Controller : ControllerBase { }
        }

        """;

    // nameof of a method that signs out is a name, not a method group: the logout is never called.
    private const string NameofLogoutShape = """
        using Microsoft.AspNetCore;
        using OpenIddict.Server.AspNetCore;
        public sealed class NameofLogoutController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public IActionResult RedirectingAuthorize()
            {
                _ = HttpContext.GetOpenIddictServerRequest() ?? throw new System.InvalidOperationException("no request");
                return RedirectToAction(nameof(LogoutAsync));
            }

            private Task LogoutAsync() => HttpContext.SignOutAsync();
        }
        """;

    // The pass-through authorize action more faithfully: a claim-destination lambda, AuthenticationProperties with a
    // RedirectUri, and a private sign-out helper next to the action that the action never calls.
    private const string FaithfulAuthorizeShape = """
        using Microsoft.AspNetCore;
        using OpenIddict.Server.AspNetCore;
        public sealed class FaithfulAuthorizationController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public async Task<IActionResult> FaithfulAuthorizeAsync()
            {
                var request = HttpContext.GetOpenIddictServerRequest() ?? throw new System.InvalidOperationException("no request");
                AuthenticateResult result = await HttpContext.AuthenticateAsync("Identity.Application");
                if (result is null)
                {
                    return Challenge(new AuthenticationProperties { RedirectUri = "/connect/authorize" }, "Identity.Application");
                }

                string[] claims = ["sub", "email"];
                string[][] destinations = System.Array.ConvertAll(claims, claim => GetDestinations(claim));
                return destinations.Length == 0 ? Ok() : SignIn(request, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            }

            private static string[] GetDestinations(string claim) => claim == "sub" ? ["access_token"] : ["access_token", "id_token"];

            private async Task<IActionResult> SignOutAsync()
            {
                await HttpContext.SignOutAsync("Identity.Application");
                return SignOut(new AuthenticationProperties { RedirectUri = "/" }, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            }
        }
        """;

    // A function-pointer call in a pass-through body; the compilation allows unsafe code.
    private const string FunctionPointerShape = """
        using Microsoft.AspNetCore;
        public sealed class FunctionPointerController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public unsafe IActionResult PointerAuthorize()
            {
                _ = HttpContext.GetOpenIddictServerRequest();
                delegate*<void> pointer = &Nothing;
                pointer();
                return Ok();
            }

            private static void Nothing() { }
        }
        """;

    // The scheme reaches AuthenticateAsync only in a callee: the suppressor reads the action's own body only.
    private const string SchemeOnlyInACalleeShape = """
        using OpenIddict.Server.AspNetCore;
        public sealed class SchemeInCalleeController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public async Task<IActionResult> SchemeOnlyInCalleeAsync()
            {
                await AuthenticateWithServerAsync();
                return Ok();
            }

            private Task<AuthenticateResult> AuthenticateWithServerAsync() => HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }
        """;

    /// <summary>
    /// Reports the given id on every <c>[IgnoreAntiforgeryToken]</c> (on the attribute) or on the name of every method
    /// with <c>[HttpPost]</c> or <c>[IgnoreAntiforgeryToken]</c> (on the method name); the message is the member name.
    /// </summary>
    private const string AntiforgeryAnalyzerSource = """
        using System.Collections.Immutable;
        using System.Linq;
        using Microsoft.CodeAnalysis;
        using Microsoft.CodeAnalysis.CSharp;
        using Microsoft.CodeAnalysis.CSharp.Syntax;
        using Microsoft.CodeAnalysis.Diagnostics;

        [DiagnosticAnalyzer(LanguageNames.CSharp)]
        public sealed class AntiforgeryAnalyzer : DiagnosticAnalyzer
        {
            private readonly DiagnosticDescriptor _rule;
            private readonly bool _onAttribute;

            public AntiforgeryAnalyzer(string id, bool onAttribute)
            {
                _rule = new DiagnosticDescriptor(id, "Antiforgery", "{0}", "Test", DiagnosticSeverity.Warning, true);
                _onAttribute = onAttribute;
            }

            public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(_rule);

            public override void Initialize(AnalysisContext context)
            {
                context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
                context.EnableConcurrentExecution();
                if (_onAttribute)
                {
                    context.RegisterSyntaxNodeAction(ReportOnAttribute, SyntaxKind.Attribute);
                }
                else
                {
                    context.RegisterSyntaxNodeAction(ReportOnMethodName, SyntaxKind.MethodDeclaration);
                }
            }

            private void ReportOnAttribute(SyntaxNodeAnalysisContext c)
            {
                AttributeSyntax attribute = (AttributeSyntax)c.Node;
                if (!Is(attribute, "IgnoreAntiforgeryToken"))
                {
                    return;
                }
                string owner = attribute.Parent.Parent switch
                {
                    MethodDeclarationSyntax method => method.Identifier.ValueText,
                    BaseTypeDeclarationSyntax type => type.Identifier.ValueText,
                    _ => "?",
                };
                c.ReportDiagnostic(Diagnostic.Create(_rule, attribute.GetLocation(), owner));
            }

            private void ReportOnMethodName(SyntaxNodeAnalysisContext c)
            {
                MethodDeclarationSyntax method = (MethodDeclarationSyntax)c.Node;
                if (method.AttributeLists.SelectMany(l => l.Attributes).Any(a => Is(a, "HttpPost") || Is(a, "IgnoreAntiforgeryToken")))
                {
                    c.ReportDiagnostic(Diagnostic.Create(_rule, method.Identifier.GetLocation(), method.Identifier.ValueText));
                }
            }

            private static bool Is(AttributeSyntax attribute, string name)
            {
                string simple = attribute.Name switch
                {
                    QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
                    SimpleNameSyntax plain => plain.Identifier.ValueText,
                    _ => string.Empty,
                };
                return simple == name || simple == name + "Attribute";
            }
        }
        """;

    private static readonly MetadataReference[] _coreReferences = TestGateAnalyzerHarness.CoreReferences();

    private static readonly MetadataReference[] _stubReferences = StubReferences(new StubVariant());

    private static readonly Func<string, bool, DiagnosticAnalyzer> _antiforgeryAnalyzer =
        StandInCompilation.LoadAnalyzer(AntiforgeryAnalyzerSource, "AntiforgeryAnalyzer");

    /// <summary>
    /// The core references plus the stand-in assemblies, each publicly signed with the real public key of its
    /// assembly, changed as <paramref name="variant"/> says.
    /// </summary>
    private static MetadataReference[] StubReferences(StubVariant variant)
    {
        List<MetadataReference> references = [.. _coreReferences];
        foreach ((string name, string source) in _stubAssemblies.Where(stub => !variant.Omitted.Contains(stub.Name, StringComparer.Ordinal)))
        {
            string stubSource = name == variant.ReplacedName ? variant.ReplacementSource : source;
            string publicKey = name == variant.RekeyedName ? variant.RekeyedPublicKey : PublicKeyOf(name);
            references.Add(StandInCompilation.EmitReference(name == variant.Renamed ? "Wrong." + name : name, stubSource, references, publicKey));
        }
        return [.. references];
    }

    private static string PublicKeyOf(string assemblyName) =>
        assemblyName.StartsWith("OpenIddict", StringComparison.Ordinal) ? OpenIddictPublicKey : MicrosoftPublicKey;

    private static async Task<Dictionary<string, bool>> SuppressedByMemberAsync(Compilation compilation, string reportedId, bool onAttribute)
    {
        ImmutableArray<Diagnostic> diagnostics = await SuppressorHarness.RunAsync(
            compilation, _antiforgeryAnalyzer(reportedId, onAttribute), new OpenIddictPassThroughSuppressor());

        Assert.All(diagnostics, d => Assert.Equal(reportedId, d.Id));
        return diagnostics.ToDictionary(d => d.GetMessage(CultureInfo.InvariantCulture), d => d.IsSuppressed, StringComparer.Ordinal);
    }

    private static string App(string declarations) => Lookalikes + AppPrefix + declarations + "\n}\n";

    private static void AssertSuppressed(Dictionary<string, bool> byMember, string member) =>
        Assert.True(byMember.GetValueOrDefault(member), $"{member} should be suppressed");

    /// <summary>
    /// The member must have no suppressed finding; in the method-name mode it must have a finding, so the case is not
    /// vacuous.
    /// </summary>
    private static void AssertKept(Dictionary<string, bool> byMember, string member, bool onAttribute)
    {
        Assert.False(byMember.GetValueOrDefault(member), $"{member} should not be suppressed");
        Assert.True(onAttribute || byMember.ContainsKey(member), $"{member} should have a finding");
    }

    private static TheoryData<string, string, bool> InBothModes(params (string Member, string Declarations)[] cases)
    {
        TheoryData<string, string, bool> data = [];
        foreach ((string member, string declarations) in cases)
        {
            foreach (bool onAttribute in (bool[])[true, false])
            {
                data.Add(member, declarations, onAttribute);
            }
        }
        return data;
    }

    public static TheoryData<string, string, bool> SuppressedCases()
    {
        return InBothModes(
            ("RedirectingAuthorize", NameofLogoutShape),
            ("FaithfulAuthorizeAsync", FaithfulAuthorizeShape),
            ("AuthorizeAsync", AuthorizeShape),
            ("ExchangeAsync", ExchangeShape),
            ("UserinfoAsync", UserinfoShape),
            ("IntrospectAsync", ExpressionBodiedShape),
            ("Token", StaticHelperShape));
    }

    public static TheoryData<string, string, bool> KeptCases()
    {
        return InBothModes(
            ("Save", NoOpenIddictShape),
            ("Authorize", NoAttributeShape),
            ("ClassAuthorize", ClassLevelShape),
            ("OtherAuthorize", OtherHelperShape),
            ("OtherUserinfoAsync", OtherSchemeShape),
            ("Bare", BareSchemeShape),
            ("Named", NameofSchemeShape),
            ("NamedArgumentAsync", NameofArgumentShape),
            ("SignInOnly", SignInSchemeShape),
            ("LogoutPost", InlineLogoutShape),
            ("EndSession", SignOutWithHelperShape),
            ("LogoutAsync", SignOutAsyncShape),
            ("UserinfoSignOutAsync", UserinfoWithSignOutAsyncShape),
            ("EndSessionResultAsync", SignOutResultShape),
            ("EndSessionDerivedAsync", DerivedSignOutResultShape),
            ("EndSessionWithPropertiesAsync", SignOutWithPropertiesShape),
            ("EndSessionTargetTypedAsync", TargetTypedSignOutResultShape),
            ("EndSessionOverrideAsync", OverriddenSignOutShape),
            ("SchemeOnlyInCalleeAsync", SchemeOnlyInACalleeShape));
    }

    [Theory]
    [MemberData(nameof(SuppressedCases))]
    public async Task Ca5391_IsSuppressedOnOpenIddictPassThroughActionsAsync(string member, string declarations, bool onAttribute)
    {
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(declarations), _stubReferences), Ca5391, onAttribute);

        AssertSuppressed(byMember, member);
    }

    [Theory]
    [MemberData(nameof(KeptCases))]
    public async Task Ca5391_IsKeptOnEveryOtherActionAsync(string member, string declarations, bool onAttribute)
    {
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(declarations), _stubReferences), Ca5391, onAttribute);

        AssertKept(byMember, member, onAttribute);
    }

    [Theory]
    [InlineData(ViewFeatures, "UserinfoAsync", UserinfoShape, true)]
    [InlineData(ViewFeatures, "AuthorizeAsync", AuthorizeShape, false)]
    [InlineData(OpenIddictServer, "AuthorizeAsync", AuthorizeShape, true)]
    [InlineData(OpenIddictServer, "UserinfoAsync", UserinfoShape, false)]
    [InlineData(AuthenticationAbstractions, "UserinfoAsync", UserinfoShape, true)]
    [InlineData(AuthenticationAbstractions, "IntrospectAsync", ExpressionBodiedShape, false)]
    [InlineData(MvcCore, "AuthorizeAsync", AuthorizeShape, true)]
    [InlineData(MvcCore, "UserinfoAsync", UserinfoShape, false)]
    public async Task TheSameTypesInAWronglyNamedAssembly_KeepCa5391Async(string renamed, string member, string declarations, bool onAttribute)
    {
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(declarations), StubReferences(new StubVariant { Renamed = renamed })), Ca5391, onAttribute);

        AssertKept(byMember, member, onAttribute);
    }

    [Theory]
    [InlineData("AuthorizeAsync", AuthorizeShape, true)]
    [InlineData("UserinfoAsync", UserinfoShape, false)]
    public async Task OpenIddictTypesFromTheConsumersOwnSource_KeepCa5391Async(string member, string declarations, bool onAttribute)
    {
        MetadataReference[] withoutServer = StubReferences(new StubVariant { Omitted = [OpenIddictServer] });
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(SourceOpenIddictServer + App(declarations), withoutServer), Ca5391, onAttribute);

        AssertKept(byMember, member, onAttribute);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASourceDefaultsNextToTheReferencedOne_KeepsCa5391Async(bool onAttribute)
    {
        const string SourceDefaults =
            "namespace OpenIddict.Server.AspNetCore { public static class OpenIddictServerAspNetCoreDefaults { public const string AuthenticationScheme = \"x\"; } }\n";
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(SourceDefaults + App(UserinfoShape), _stubReferences), Ca5391, onAttribute);

        AssertKept(byMember, "UserinfoAsync", onAttribute);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheHelpersAtTheirOldWrongName_KeepCa5391Async(bool onAttribute)
    {
        MetadataReference[] oldName = StubReferences(new StubVariant { ReplacedName = OpenIddictServer, ReplacementSource = OldNameOpenIddictServer });
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(OldNameHelperShape), oldName), Ca5391, onAttribute);

        AssertKept(byMember, "OldNameAuthorize", onAttribute);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASourceControllerBaseNextToTheReferencedOne_KeepsCa5391Async(bool onAttribute)
    {
        const string SourceControllerBase = "namespace Microsoft.AspNetCore.Mvc { public abstract class ControllerBase { } }\n";
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(SourceControllerBase + App(UserinfoShape), _stubReferences), Ca5391, onAttribute);

        AssertKept(byMember, "UserinfoAsync", onAttribute);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithoutTheOpenIddictServerAssembly_NothingIsSuppressedAsync(bool onAttribute)
    {
        // The same action is suppressed with the assembly referenced, and kept once it is gone (its types then come
        // from the consumer's source, the only way the action still compiles).
        Dictionary<string, bool> withServer = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(AuthorizeShape), _stubReferences), Ca5391, onAttribute);

        AssertSuppressed(withServer, "AuthorizeAsync");

        MetadataReference[] withoutServer = StubReferences(new StubVariant { Omitted = [OpenIddictServer] });
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(SourceOpenIddictServer + App(AuthorizeShape), withoutServer), Ca5391, onAttribute);

        AssertKept(byMember, "AuthorizeAsync", onAttribute);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OpenIddictTypesInACompilationNamedLikeTheirAssembly_KeepCa5391Async(bool onAttribute)
    {
        MetadataReference[] withoutServer = StubReferences(new StubVariant { Omitted = [OpenIddictServer] });
        Compilation compilation = TestGateAnalyzerHarness.CompileWithoutErrors(SourceOpenIddictServer + App(AuthorizeShape), withoutServer)
            .WithAssemblyName(OpenIddictServer);

        AssertKept(await SuppressedByMemberAsync(compilation, Ca5391, onAttribute), "AuthorizeAsync", onAttribute);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MvcCoreTypesInACompilationNamedLikeTheirAssembly_KeepCa5391Async(bool onAttribute)
    {
        MetadataReference[] withoutMvcCore = StubReferences(
            new StubVariant { Omitted = [MvcCore], ReplacedName = ViewFeatures, ReplacementSource = AttributeOnlyViewFeatures });
        Compilation compilation = TestGateAnalyzerHarness.CompileWithoutErrors(SourceMvcCore + App(AuthorizeShape), withoutMvcCore)
            .WithAssemblyName(MvcCore);

        AssertKept(await SuppressedByMemberAsync(compilation, Ca5391, onAttribute), "AuthorizeAsync", onAttribute);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnotherRuleOnAPassThroughAction_IsNotSuppressedAsync(bool onAttribute)
    {
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(UserinfoShape), _stubReferences), "CA1515", onAttribute);

        AssertKept(byMember, "UserinfoAsync", onAttribute);
    }

    [Fact]
    public void TheStandInAssemblies_CarryTheRealPublicKeyTokens()
    {
        Compilation compilation = TestGateAnalyzerHarness.CompileWithoutErrors("internal static class Probe { }", _stubReferences);
        Dictionary<string, string> tokens = _stubReferences
            .Select(reference => compilation.GetAssemblyOrModuleSymbol(reference))
            .OfType<IAssemblySymbol>()
            .ToDictionary(a => a.Identity.Name, a => Convert.ToHexStringLower(a.Identity.PublicKeyToken.AsSpan()), StringComparer.Ordinal);

        string[] microsoftAssemblies = [ViewFeatures, MvcCore, AuthenticationAbstractions, HttpResults, IdentityAssembly, "Microsoft.AspNetCore.Http.Abstractions"];
        Assert.All(microsoftAssemblies, name => Assert.Equal("adb9793829ddae60", tokens[name]));
        Assert.Equal("35a561290d20de2f", tokens[OpenIddictServer]);
    }

    // Each assembly once unsigned and once signed with the other vendor's key, in both modes.
    public static TheoryData<string, string, string, string, bool> TokenPinCases()
    {
        (string Assembly, string PublicKey, string Member, string Declarations)[] pins =
        [
            (OpenIddictServer, string.Empty, "AuthorizeAsync", AuthorizeShape),
            (OpenIddictServer, MicrosoftPublicKey, "AuthorizeAsync", AuthorizeShape),
            (ViewFeatures, string.Empty, "UserinfoAsync", UserinfoShape),
            (ViewFeatures, OpenIddictPublicKey, "UserinfoAsync", UserinfoShape),
            (AuthenticationAbstractions, string.Empty, "UserinfoAsync", UserinfoShape),
            (AuthenticationAbstractions, OpenIddictPublicKey, "UserinfoAsync", UserinfoShape),
            (MvcCore, string.Empty, "AuthorizeAsync", AuthorizeShape),
            (MvcCore, OpenIddictPublicKey, "AuthorizeAsync", AuthorizeShape),
        ];
        TheoryData<string, string, string, string, bool> data = [];
        foreach ((string assembly, string publicKey, string member, string declarations) in pins)
        {
            foreach (bool onAttribute in (bool[])[true, false])
            {
                data.Add(assembly, publicKey, member, declarations, onAttribute);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(TokenPinCases))]
    public async Task TheRightNameWithoutTheRightPublicKeyToken_KeepsCa5391Async(
        string assembly, string publicKey, string member, string declarations, bool onAttribute)
    {
        MetadataReference[] rekeyed = StubReferences(new StubVariant { RekeyedName = assembly, RekeyedPublicKey = publicKey });
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(declarations), rekeyed), Ca5391, onAttribute);

        AssertKept(byMember, member, onAttribute);
    }

    /// <summary>
    /// A userinfo-shaped pass-through action named <paramref name="member"/> (in a controller named after it) that runs
    /// <paramref name="statements"/> after its AuthenticateAsync and declares <paramref name="members"/> next to it.
    /// </summary>
    private static string Endpoint(string member, string statements, string members)
    {
        return $$"""
            using OpenIddict.Server.AspNetCore;
            public class {{member}}Controller : Controller
            {
                [HttpPost]
                [IgnoreAntiforgeryToken]
                public async Task<IActionResult> {{member}}()
                {
                    AuthenticateResult result = await HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
                    {{statements}}
                    return result is null ? null : Ok();
                }

                {{members}}
            }
            """;
    }

    private static (string Member, string Declarations) Case(string member, string statements, string members) =>
        (member, Endpoint(member, statements, members));

    // A chain Level1 -> ... -> Level<levels>; the last level has an empty body.
    private static string Chain(int levels)
    {
        StringBuilder chain = new();
        for (int level = 1; level < levels; level++)
        {
            chain.Append(CultureInfo.InvariantCulture, $"private static void Level{level}() => Level{level + 1}();\n");
        }
        chain.Append(CultureInfo.InvariantCulture, $"private static void Level{levels}() {{ }}\n");
        return chain.ToString();
    }

    public static TheoryData<string, string, bool> ClosureSuppressedCases()
    {
        return InBothModes(
            Case("PlainEndpointAsync", string.Empty, string.Empty),
            Case("QuietCalleeAsync", "await QuietAsync();", "private Task QuietAsync() => Task.CompletedTask;"),
            Case(
                "CycleWithoutSignOutAsync",
                "await PingAsync(2);",
                "private Task PingAsync(int n) => n > 0 ? PongAsync(n - 1) : Task.CompletedTask; private Task PongAsync(int n) => PingAsync(n);"));
    }

    public static TheoryData<string, string, bool> SignOutReturnCases()
    {
        return InBothModes(
            Case("ReturnsSignOutResultAsync", "_ = MakeSignOut();", "private static SignOutResult MakeSignOut() => null;"),
            Case("ReturnsDerivedAsync", "_ = MakeDerived();", "private sealed class ServerSignOut : SignOutResult { } private static ServerSignOut MakeDerived() => null;"),
            Case("ReturnsTaskOfSignOutResultAsync", "_ = await MakeSignOutAsync();", "private static Task<SignOutResult> MakeSignOutAsync() => Task.FromResult<SignOutResult>(null);"),
            Case("ReturnsValueTaskOfSignOutResultAsync", "_ = await MakeSignOutValueAsync();", "private static ValueTask<SignOutResult> MakeSignOutValueAsync() => default;"),
            Case("TypedResultsSignOutAsync", "_ = Microsoft.AspNetCore.Http.TypedResults.SignOut();", string.Empty),
            Case(
                "ReturnsTaskOfSignOutHttpResultAsync",
                "_ = await MakeHttpSignOutAsync();",
                "private static Task<Microsoft.AspNetCore.Http.HttpResults.SignOutHttpResult> MakeHttpSignOutAsync() => Task.FromResult<Microsoft.AspNetCore.Http.HttpResults.SignOutHttpResult>(null);"),
            Case("ResultsSignOutAsync", "_ = Microsoft.AspNetCore.Http.Results.SignOut();", string.Empty));
    }

    public static TheoryData<string, string, bool> SignOutServiceCases()
    {
        return InBothModes(
            Case(
                "AuthenticationServiceSignOutAsync",
                "await _service.SignOutAsync(HttpContext, \"Cookies\", null);",
                "private readonly IAuthenticationService _service = null;"),
            Case(
                "AuthenticationServiceImplementationAsync",
                "await new CookieService().SignOutAsync(HttpContext, \"Cookies\", null);",
                """
                private sealed class CookieService : IAuthenticationService
                {
                    public Task<AuthenticateResult> AuthenticateAsync(Microsoft.AspNetCore.Http.HttpContext context, string scheme) => null;
                    public Task SignOutAsync(Microsoft.AspNetCore.Http.HttpContext context, string scheme, AuthenticationProperties properties) => Task.CompletedTask;
                }
                """),
            Case(
                "SignInManagerSignOutAsync",
                "await _signInManager.SignOutAsync();",
                "private readonly Microsoft.AspNetCore.Identity.SignInManager<object> _signInManager = null;"),
            Case(
                "SignInManagerOverrideAsync",
                "await new AppSignInManager().SignOutAsync();",
                "private sealed class AppSignInManager : Microsoft.AspNetCore.Identity.SignInManager<object> { public override Task SignOutAsync() => Task.CompletedTask; }"));
    }

    public static TheoryData<string, string, bool> CalleeSignOutCases()
    {
        return InBothModes(
            Case("PrivateCalleeAsync", "await LeaveAsync();", "private Task LeaveAsync() => HttpContext.SignOutAsync();"),
            Case(
                "StaticInAnotherTypeAsync",
                "await Session.EndAsync(HttpContext);",
                "private static class Session { public static Task EndAsync(Microsoft.AspNetCore.Http.HttpContext context) => context.SignOutAsync(); }"),
            Case(
                "InstanceInAnotherTypeAsync",
                "await new Ender().EndAsync(HttpContext);",
                "private sealed class Ender { public Task EndAsync(Microsoft.AspNetCore.Http.HttpContext context) => context.SignOutAsync(); }"),
            ("ExtensionCalleeAsync", Endpoint("ExtensionCalleeAsync", "await HttpContext.EndSessionAsync();", string.Empty)
                + "\npublic static class SessionExtensions { public static Task EndSessionAsync(this Microsoft.AspNetCore.Http.HttpContext context) => context.SignOutAsync(); }\n"),
            Case("LocalFunctionAsync", "await LeaveAsync(); Task LeaveAsync() => HttpContext.SignOutAsync();", string.Empty),
            Case(
                "ConstructorCalleeAsync",
                "_ = new Leaver(HttpContext);",
                "private sealed class Leaver { public Leaver(Microsoft.AspNetCore.Http.HttpContext context) { _ = context.SignOutAsync(); } }"),
            Case("GetterCalleeAsync", "await Leaving;", "private Task Leaving { get => HttpContext.SignOutAsync(); }"),
            Case("ExpressionBodiedPropertyAsync", "await Leaving;", "private Task Leaving => HttpContext.SignOutAsync();"),
            Case("SetterCalleeAsync", "Target = HttpContext;", "private Microsoft.AspNetCore.Http.HttpContext Target { set => _ = value.SignOutAsync(); }"),
            Case("CompoundAssignmentGetterAsync", "Counter += 1;", "private int Counter { get { _ = HttpContext.SignOutAsync(); return 0; } set { } }"),
            Case(
                "ChainOfCalleesAsync",
                "await FirstAsync();",
                "private Task FirstAsync() => SecondAsync(); private Task SecondAsync() => ThirdAsync(); private Task ThirdAsync() => HttpContext.SignOutAsync();"),
            Case(
                "CycleWithSignOutAsync",
                "await PingAsync(2);",
                "private Task PingAsync(int n) => n > 0 ? PongAsync(n - 1) : HttpContext.SignOutAsync(); private Task PongAsync(int n) => PingAsync(n);"));
    }

    public static TheoryData<string, string, bool> IndirectCalleeSignOutCases()
    {
        const string Leave = "private Task LeaveAsync() => HttpContext.SignOutAsync();";
        return InBothModes(
            Case("MethodGroupValueAsync", "System.Func<Task> leave = LeaveAsync; _ = leave;", Leave),
            Case("MethodGroupToTaskRunAsync", "await Task.Run(LeaveAsync);", Leave),
            Case(
                "ExplicitCastAsync",
                "_ = (Token)HttpContext;",
                "private sealed class Token { public static explicit operator Token(Microsoft.AspNetCore.Http.HttpContext context) { _ = context.SignOutAsync(); return new Token(); } }"),
            Case(
                "ImplicitConversionAsync",
                "Ticket ticket = HttpContext; _ = ticket;",
                "private sealed class Ticket { public static implicit operator Ticket(Microsoft.AspNetCore.Http.HttpContext context) { _ = context.SignOutAsync(); return new Ticket(); } }"),
            Case(
                "BinaryOperatorAsync",
                "_ = new Session() + HttpContext;",
                "private sealed class Session { public static Session operator +(Session left, Microsoft.AspNetCore.Http.HttpContext right) { _ = right.SignOutAsync(); return left; } }"),
            Case(
                "MemberAccessMethodGroupAsync",
                "Ender ender = new(); await Task.Run(ender.EndAsync);",
                "private sealed class Ender { public Task EndAsync() => Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions.SignOutAsync(null); }"),
            Case(
                "StaticInterfaceMethodAsync",
                "await ISession.EndAsync(HttpContext);",
                "private interface ISession { static Task EndAsync(Microsoft.AspNetCore.Http.HttpContext context) => context.SignOutAsync(); }"),
            Case(
                "PartialMethodAsync",
                "await Ender.EndAsync(HttpContext);",
                """
                private static partial class Ender { public static partial Task EndAsync(Microsoft.AspNetCore.Http.HttpContext context); }
                private static partial class Ender { public static partial Task EndAsync(Microsoft.AspNetCore.Http.HttpContext context) => context.SignOutAsync(); }
                """));
    }

    public static TheoryData<string, string, bool> ConstructorAndInitializerSignOutCases()
    {
        return InBothModes(
            Case(
                "ThisInitializerArgumentAsync",
                "_ = new Leaver(HttpContext);",
                """
                private sealed class Leaver
                {
                    public Leaver(Microsoft.AspNetCore.Http.HttpContext context) : this(context.SignOutAsync()) { }
                    private Leaver(Task leaving) { _ = leaving; }
                }
                """),
            Case(
                "ChainedConstructorAsync",
                "_ = new Chained(HttpContext);",
                """
                private sealed class Chained
                {
                    public Chained(Microsoft.AspNetCore.Http.HttpContext context) : this(context, 0) { }
                    private Chained(Microsoft.AspNetCore.Http.HttpContext context, int level) { _ = level; _ = context.SignOutAsync(); }
                }
                """),
            Case(
                "FieldInitializerAsync",
                "_ = new Holder();",
                "private sealed class Holder { private readonly Task _leaving = Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions.SignOutAsync(null); public Task Leaving => _leaving; }"),
            Case(
                "ImplicitBaseFieldInitializerAsync",
                "_ = new Derived();",
                """
                private class Base { private readonly Task _leaving = Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions.SignOutAsync(null); public Task Leaving => _leaving; }
                private sealed class Derived : Base { }
                """),
            Case(
                "ImplicitBaseConstructorBodyAsync",
                "_ = new DerivedFromSigningBase();",
                """
                private class SigningBase { public SigningBase() { _ = Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions.SignOutAsync(null); } }
                private sealed class DerivedFromSigningBase : SigningBase { }
                """),
            Case(
                "PrimaryConstructorBaseArgumentAsync",
                "_ = new Primary();",
                """
                private class Holding { public Holding(Task leaving) { _ = leaving; } }
                private sealed class Primary() : Holding(Leave())
                {
                    private static Task Leave() => Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions.SignOutAsync(null);
                }
                """));
    }

    public static TheoryData<string, string, bool> DelegateAndCompilerInsertedCases()
    {
        return InBothModes(
            Case(
                "DelegateFieldAsync",
                "await Leave();",
                "private static readonly System.Func<Task> Leave = () => Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions.SignOutAsync(null);"),
            Case(
                "UsingDisposeAsync",
                "using (new Scope(HttpContext)) { }",
                """
                private sealed class Scope : System.IDisposable
                {
                    private readonly Microsoft.AspNetCore.Http.HttpContext _context;
                    public Scope(Microsoft.AspNetCore.Http.HttpContext context) { _context = context; }
                    public void Dispose() => _ = _context.SignOutAsync();
                }
                """));
    }

    public static TheoryData<string, string, bool> KnownLimitCases()
    {
        return InBothModes(
            Case("VirtualCalleeAsync", "await LeaveAsync();", "protected virtual Task LeaveAsync() => HttpContext.SignOutAsync();"),
            Case(
                "InterfaceCalleeAsync",
                "await _leaver.LeaveAsync(HttpContext);",
                """
                private interface ILeaver { Task LeaveAsync(Microsoft.AspNetCore.Http.HttpContext context); }
                private sealed class Leaver : ILeaver { public Task LeaveAsync(Microsoft.AspNetCore.Http.HttpContext context) => context.SignOutAsync(); }
                private readonly ILeaver _leaver = new Leaver();
                """));
    }

    [Theory]
    [MemberData(nameof(ClosureSuppressedCases))]
    public async Task ACalleeThatDoesNotSignOut_KeepsTheSuppressionAsync(string member, string declarations, bool onAttribute)
    {
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(declarations), _stubReferences), Ca5391, onAttribute);

        AssertSuppressed(byMember, member);
    }

    [Theory]
    [MemberData(nameof(SignOutReturnCases))]
    public async Task ACallReturningASignOutResult_KeepsCa5391Async(string member, string declarations, bool onAttribute)
    {
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(declarations), _stubReferences), Ca5391, onAttribute);

        AssertKept(byMember, member, onAttribute);
    }

    [Theory]
    [MemberData(nameof(SignOutServiceCases))]
    public async Task TheServiceAndIdentitySignOuts_KeepCa5391Async(string member, string declarations, bool onAttribute)
    {
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(declarations), _stubReferences), Ca5391, onAttribute);

        AssertKept(byMember, member, onAttribute);
    }

    [Theory]
    [MemberData(nameof(CalleeSignOutCases))]
    public async Task ASignOutInAStaticallyBoundCallee_KeepsCa5391Async(string member, string declarations, bool onAttribute)
    {
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(declarations), _stubReferences), Ca5391, onAttribute);

        AssertKept(byMember, member, onAttribute);
    }

    // The action body is depth 0 and each followed call adds one: Level8's body is walked at depth 8, the deepest
    // allowed, and Level9's body at depth 9 refuses even though nothing signs out (fail closed).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AChainOfEightFollowedLevels_StaysSuppressedAsync(bool onAttribute)
    {
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(Endpoint("DeepChainAsync", "Level1();", Chain(8))), _stubReferences), Ca5391, onAttribute);

        AssertSuppressed(byMember, "DeepChainAsync");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AChainOfNineFollowedLevels_KeepsCa5391Async(bool onAttribute)
    {
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(Endpoint("DeepChainAsync", "Level1();", Chain(9))), _stubReferences), Ca5391, onAttribute);

        AssertKept(byMember, "DeepChainAsync", onAttribute);
    }

    [Theory]
    [MemberData(nameof(IndirectCalleeSignOutCases))]
    public async Task ASignOutReachedThroughAMethodGroupConversionOrOperator_KeepsCa5391Async(
        string member, string declarations, bool onAttribute)
    {
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(declarations), _stubReferences), Ca5391, onAttribute);

        AssertKept(byMember, member, onAttribute);
    }

    public static TheoryData<string, string, bool> ImplicitBaseConstructorCases()
    {
        const string SigningBase =
            "private class SigningBase { public SigningBase() { _ = Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions.SignOutAsync(null); } }\n";
        const string SignOut = "_ = Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions.SignOutAsync(null);";
        return InBothModes(
            Case("PrimaryWithoutBaseArgumentsAsync", "_ = new PrimaryNoArguments(1);", SigningBase + "private sealed class PrimaryNoArguments(int a) : SigningBase { public int A => a; }"),
            Case(
                "OptionalParameterBaseAsync",
                "_ = new DerivedFromOptional();",
                "private class OptionalBase { public OptionalBase(int x = 0) { _ = x; " + SignOut + " } } private sealed class DerivedFromOptional : OptionalBase { }"),
            Case(
                "ParamsBaseAsync",
                "_ = new DerivedFromParams();",
                "private class ParamsBase { public ParamsBase(params int[] xs) { _ = xs; " + SignOut + " } } private sealed class DerivedFromParams : ParamsBase { }"),
            Case("ExplicitConstructorWithoutInitializerAsync", "_ = new DerivedExplicit();", SigningBase + "private sealed class DerivedExplicit : SigningBase { public DerivedExplicit() { } }"),
            Case("PrimaryWithEmptyBaseArgumentsAsync", "_ = new PrimaryToBase();", SigningBase + "private sealed class PrimaryToBase() : SigningBase() { }"));
    }

    [Theory]
    [MemberData(nameof(ImplicitBaseConstructorCases))]
    public async Task ASignOutInAnImplicitlyOrPrimaryCalledBaseConstructor_KeepsCa5391Async(
        string member, string declarations, bool onAttribute)
    {
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(declarations), _stubReferences), Ca5391, onAttribute);

        AssertKept(byMember, member, onAttribute);
    }

    [Theory]
    [MemberData(nameof(ConstructorAndInitializerSignOutCases))]
    public async Task ASignOutReachedThroughAConstructorOrInitializer_KeepsCa5391Async(
        string member, string declarations, bool onAttribute)
    {
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(declarations), _stubReferences), Ca5391, onAttribute);

        AssertKept(byMember, member, onAttribute);
    }

    [Theory]
    [MemberData(nameof(DelegateAndCompilerInsertedCases))]
    public async Task KnownLimit_DelegateInvocationAndCompilerInsertedCalls_AreNotFollowedAsync(string member, string declarations, bool onAttribute)
    {
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(declarations), _stubReferences), Ca5391, onAttribute);

        AssertSuppressed(byMember, member);
    }

    [Theory]
    [MemberData(nameof(KnownLimitCases))]
    public async Task KnownLimit_VirtualOrInterfaceDispatch_IsNotFollowedAsync(string member, string declarations, bool onAttribute)
    {
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(declarations), _stubReferences), Ca5391, onAttribute);

        AssertSuppressed(byMember, member);
    }

    // Consumer code with its own SignInManager under the Identity namespace, no Identity reference: its SignOutAsync
    // is a plain source method, followed by the walk, and it signs out.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASourceSignInManagerThatSignsOut_KeepsCa5391Async(bool onAttribute)
    {
        const string SourceSignInManager = """
            namespace Microsoft.AspNetCore.Identity
            {
                public class SignInManager<TUser> where TUser : class
                {
                    public System.Threading.Tasks.Task SignOutAsync(Microsoft.AspNetCore.Http.HttpContext context) =>
                        Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions.SignOutAsync(context);
                }
            }

            """;
        MetadataReference[] withoutIdentity = StubReferences(new StubVariant { Omitted = [IdentityAssembly] });
        string source = SourceSignInManager
            + App(Endpoint("SourceSignInManagerAsync", "await new Microsoft.AspNetCore.Identity.SignInManager<object>().SignOutAsync(HttpContext);", string.Empty));

        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(source, withoutIdentity), Ca5391, onAttribute);

        AssertKept(byMember, "SourceSignInManagerAsync", onAttribute);
    }

    public static TheoryData<string, string, bool> PassThroughCases() =>
        InBothModes(("AuthorizeAsync", AuthorizeShape), ("ExchangeAsync", ExchangeShape), ("UserinfoAsync", UserinfoShape));

    [Theory]
    [MemberData(nameof(PassThroughCases))]
    public async Task WithoutTheOptionalIdentityAndHttpResultsAssemblies_ThePassThroughShapesAreSuppressedAsync(
        string member, string declarations, bool onAttribute)
    {
        MetadataReference[] withoutOptional = StubReferences(new StubVariant { Omitted = [IdentityAssembly, HttpResults] });
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(declarations), withoutOptional), Ca5391, onAttribute);

        AssertSuppressed(byMember, member);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFunctionPointerCall_DoesNotBreakTheWalkAsync(bool onAttribute)
    {
        Compilation compilation = StandInCompilation.CompileUnsafe(App(FunctionPointerShape), _stubReferences);

        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(compilation, Ca5391, onAttribute);

        Assert.True(byMember.GetValueOrDefault("PointerAuthorize"), "PointerAuthorize should be suppressed");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithoutTheHttpResultsAssembly_ControllerBaseSignOutStillKeepsCa5391Async(bool onAttribute)
    {
        MetadataReference[] withoutHttpResults = StubReferences(new StubVariant { Omitted = [HttpResults] });
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(InlineLogoutShape), withoutHttpResults), Ca5391, onAttribute);

        AssertKept(byMember, "LogoutPost", onAttribute);
    }

    // A shape for the shared pipeline case: one pass-through action (suppressed) and one action without
    // [IgnoreAntiforgeryToken] (kept) in the same controller.
    private const string PipelineShape = """
        using Microsoft.AspNetCore;
        public sealed class PipelineController : Controller
        {
            [HttpPost]
            [IgnoreAntiforgeryToken]
            public IActionResult PassThrough()
            {
                _ = HttpContext.GetOpenIddictServerRequest();
                return Ok();
            }

            [HttpPost]
            public IActionResult Posted()
            {
                _ = HttpContext.GetOpenIddictServerRequest();
                return Ok();
            }
        }
        """;

    /// <summary>
    /// The shared pipeline case, in the method-name mode: the stand-in reports on the action names.
    /// </summary>
    internal static SuppressorCase PipelineCase()
    {
        return new(
            new OpenIddictPassThroughSuppressor(),
            id => _antiforgeryAnalyzer(id, false),
            TestGateAnalyzerHarness.CompileWithoutErrors(App(PipelineShape), _stubReferences),
            "PassThrough",
            "Posted");
    }

    // #895: a name inside nameof runs nothing. A property whose getter signs out, named inside nameof, keeps the
    // suppression; the same property read keeps CA5391 (the GetterCalleeAsync and ExpressionBodiedPropertyAsync rows).
    public static TheoryData<string, string, bool> NameofSuppressedCases()
    {
        return InBothModes(
            Case("NameofPropertyAsync", "_ = nameof(Leaving);", "private Task Leaving => HttpContext.SignOutAsync();"),
            Case(
                "NameofStaticPropertyAsync",
                "_ = nameof(Holder.Leaving);",
                "private static class Holder { public static Task Leaving => Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions.SignOutAsync(null); }"),
            Case("NameofGetterBlockAsync", "_ = nameof(Leaving);", "private Task Leaving { get => HttpContext.SignOutAsync(); }"),
            Case(
                "NameofStaticMethodAsync",
                "_ = nameof(Holder.LeaveAsync);",
                "private static class Holder { public static Task LeaveAsync(Microsoft.AspNetCore.Http.HttpContext context) => context.SignOutAsync(); }"));
    }

    // #895: nameof skips only the name; a real use next to it still refuses.
    public static TheoryData<string, string, bool> NameofKeptCases()
    {
        return InBothModes(
            Case("NameofThenReadAsync", "_ = nameof(Leaving); await Leaving;", "private Task Leaving => HttpContext.SignOutAsync();"),
            Case("NameofThenCallAsync", "_ = nameof(LeaveAsync); await LeaveAsync();", "private Task LeaveAsync() => HttpContext.SignOutAsync();"),
            Case(
                "UserNameofMethodAsync",
                "nameof(Leaving);",
                "private Task Leaving => HttpContext.SignOutAsync(); private static void nameof(Task leaving) { }"));
    }

    // #895, review M1: a late-bound call named nameof (two user overloads and a dynamic argument, or a dynamic local
    // named nameof) binds to no symbol, like the real nameof, but evaluates its arguments: the getter runs and CA5391
    // stays. The dynamic binder needs Microsoft.CSharp.
    public static TheoryData<string, string, bool> LateBoundNameofCases()
    {
        return InBothModes(
            Case(
                "DynamicUserNameofAsync",
                "dynamic other = 0; nameof(Leaving, other);",
                "private Task Leaving => HttpContext.SignOutAsync(); private static void nameof(object leaving, object other) { } private static void nameof(Task leaving, string other) { }"),
            Case(
                "DynamicLocalNameofAsync",
                "dynamic nameof = null; nameof(Leaving);",
                "private Task Leaving => HttpContext.SignOutAsync();"));
    }

    [Theory]
    [MemberData(nameof(LateBoundNameofCases))]
    public async Task ALateBoundCallNamedNameof_KeepsCa5391Async(string member, string declarations, bool onAttribute)
    {
        string directory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        MetadataReference[] withBinder =
        [
            .. _stubReferences,
            .. ((string[])["Microsoft.CSharp.dll", "System.Linq.Expressions.dll", "System.Core.dll"])
                .Select(file => MetadataReference.CreateFromFile(Path.Combine(directory, file))),
        ];
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(declarations), withBinder), Ca5391, onAttribute);

        AssertKept(byMember, member, onAttribute);
    }

    [Theory]
    [MemberData(nameof(NameofSuppressedCases))]
    public async Task AMemberThatSignsOutNamedOnlyInNameof_KeepsTheSuppressionAsync(string member, string declarations, bool onAttribute)
    {
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(declarations), _stubReferences), Ca5391, onAttribute);

        AssertSuppressed(byMember, member);
    }

    [Theory]
    [MemberData(nameof(NameofKeptCases))]
    public async Task ASignOutUsedNextToANameof_KeepsCa5391Async(string member, string declarations, bool onAttribute)
    {
        Dictionary<string, bool> byMember = await SuppressedByMemberAsync(
            TestGateAnalyzerHarness.CompileWithoutErrors(App(declarations), _stubReferences), Ca5391, onAttribute);

        AssertKept(byMember, member, onAttribute);
    }

    /// <summary>
    /// How a reference set differs from the standard one: the assembly named <see cref="Renamed"/> gets the name
    /// <c>Wrong.&lt;name&gt;</c>, the ones in <see cref="Omitted"/> are left out, the one named <see cref="ReplacedName"/>
    /// is compiled from <see cref="ReplacementSource"/>, and the one named <see cref="RekeyedName"/> is signed with
    /// <see cref="RekeyedPublicKey"/> (hex; empty leaves it unsigned).
    /// </summary>
    private sealed record StubVariant
    {
        public string Renamed { get; init; } = string.Empty;

        public IReadOnlyList<string> Omitted { get; init; } = [];

        public string ReplacedName { get; init; } = string.Empty;

        public string ReplacementSource { get; init; } = string.Empty;

        public string RekeyedName { get; init; } = string.Empty;

        public string RekeyedPublicKey { get; init; } = string.Empty;
    }
}
