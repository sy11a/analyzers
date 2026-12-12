using System.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Arch.Pack;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// <see cref="QueryHelpers.PrintResolverErrorAsync"/>: the resolver's wording for an unknown and an ambiguous symbol on stderr,
/// exit code 1, and a resolved outcome is a contract violation. The console is process wide, so the class shares the console
/// collection.
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class QueryHelpersTests
{
    [Fact]
    public async Task AnUnknownSymbol_IsOneStderrLineAndExitCodeOneAsync()
    {
        using ConsoleCapture console = new();

        int exitCode = await QueryHelpers.PrintResolverErrorAsync(new SymbolOutcome.Unknown("App.Missing"));

        Assert.Equal(1, exitCode);
        Assert.Equal("sy11a-arch: unknown symbol App.Missing" + Environment.NewLine, console.Error);
        Assert.Empty(console.Output);
    }

    [Fact]
    public async Task AnAmbiguousSymbol_NamesTheArgumentThenEachCandidateOnItsOwnLineAsync()
    {
        using ConsoleCapture console = new();

        int exitCode = await QueryHelpers.PrintResolverErrorAsync(new SymbolOutcome.Ambiguous("Run", ["M:App.A.Run", "M:App.B.Run"]));

        Assert.Equal(1, exitCode);
        Assert.Equal(
            string.Join(Environment.NewLine, "sy11a-arch: ambiguous symbol Run", "M:App.A.Run", "M:App.B.Run") + Environment.NewLine,
            console.Error);
        Assert.Empty(console.Output);
    }

    [Fact]
    public async Task AnAmbiguousSymbolWithoutCandidates_IsTheHeadLineAloneAsync()
    {
        using ConsoleCapture console = new();

        int exitCode = await QueryHelpers.PrintResolverErrorAsync(new SymbolOutcome.Ambiguous("Run", []));

        Assert.Equal(1, exitCode);
        Assert.Equal("sy11a-arch: ambiguous symbol Run" + Environment.NewLine, console.Error);
    }

    [Fact]
    public async Task ANullOutcome_IsAContractViolationNamingNullAsync()
    {
        using ConsoleCapture console = new();

        UnreachableException violation = await Assert.ThrowsAsync<UnreachableException>(async () => await QueryHelpers.PrintResolverErrorAsync(null!));

        Assert.Equal("PrintResolverErrorAsync called with null (must be Unknown or Ambiguous).", violation.Message);
        Assert.Empty(console.Error);
    }

    [Fact]
    public async Task AResolvedOutcome_IsAContractViolationNamingItsKindAsync()
    {
        INamedTypeSymbol symbol = CSharpCompilation.Create("App", [CSharpSyntaxTree.ParseText("class Widget { }", cancellationToken: TestContext.Current.CancellationToken)])
            .GetTypeByMetadataName("Widget")!;
        using ConsoleCapture console = new();

        UnreachableException violation = await Assert.ThrowsAsync<UnreachableException>(async () => await QueryHelpers.PrintResolverErrorAsync(new SymbolOutcome.Resolved(symbol)));

        Assert.Equal("PrintResolverErrorAsync called with Resolved (must be Unknown or Ambiguous).", violation.Message);
        Assert.Empty(console.Error);
    }
}
