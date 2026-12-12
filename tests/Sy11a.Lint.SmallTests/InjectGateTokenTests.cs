using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The inject's names are gate tokens (0006 step 2, point 7), exactly as the <c>Sy11aLint*</c> names are: a repository build file
/// that uses one is SY-BUILDPROP. <c>sy11a-inject</c> with a hyphen is not a token.
/// </summary>
public sealed class InjectGateTokenTests : IDisposable
{
    private const string Rule = "SY-BUILDPROP";

    private readonly TestRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    private List<Finding> Scan()
    {
        _ = _repo.AddScanned("App", "net10.0", p => p with { ProjectPath = _repo.FullPath("src/App/App.csproj") });
        return [.. _repo.Build().Findings.Where(f => string.Equals(f.RuleId, Rule, StringComparison.Ordinal))];
    }

    private static bool Names(List<Finding> findings, int line, string message) =>
        findings.Exists(f => string.Equals(f.Path, "Directory.Build.props", StringComparison.Ordinal) && f.StartLine == line && string.Equals(f.Message, message, StringComparison.Ordinal));

    [Theory]
    [InlineData("Sy11aInjectFile")]
    [InlineData("Sy11aInjectProfileGlobalConfig")]
    [InlineData("Sy11aInjectAnything")]
    [InlineData("Sy11aInjectPolicyProps")]
    public void AnElementNamedAsAnInjectToken_IsBuildPropAtItsLine(string name)
    {
        _ = _repo.WriteSource("Directory.Build.props", TestRepo.PropsWith($"    <{name}>x</{name}>"));

        List<Finding> findings = Scan();

        Assert.True(
            Names(findings, 3, $"{name} is a gate token; remove the element"),
            string.Join(Environment.NewLine, findings.Select(f => FindingFormat.Where(f) + " " + f.Message)));
    }

    [Theory]
    [InlineData("$(_Sy11aInjectX)", "_Sy11aInjectX")]
    [InlineData("$(Sy11aInjectFile)", "Sy11aInjectFile")]
    [InlineData("run sy11a.inject now", "sy11a.inject")]
    [InlineData("see sy11a.inject.props", "sy11a.inject")]
    public void AnInjectTokenInATextNode_IsBuildProp(string text, string token)
    {
        _ = _repo.WriteSource("Directory.Build.props", TestRepo.PropsWith($"    <Foo>{text}</Foo>"));

        List<Finding> findings = Scan();

        Assert.True(
            Names(findings, 3, $"{token} is a gate token; remove the value or move it to where the package sets it"),
            string.Join(Environment.NewLine, findings.Select(f => FindingFormat.Where(f) + " " + f.Message)));
    }

    [Fact]
    public void AnInjectTokenInAnAttributeValue_IsBuildProp()
    {
        _ = _repo.WriteSource("Directory.Build.props", TestRepo.PropsWith("    <Foo Bar=\"load sy11a.inject here\" />"));

        List<Finding> findings = Scan();

        Assert.True(Names(findings, 3, "sy11a.inject is a gate token; remove the value or move it to where the package sets it"));
    }

    [Theory]
    [InlineData("run sy11a-inject now")]
    [InlineData("sy11a-injection")]
    [InlineData("xSy11aInject")]
    public void ALookalikeThatIsNotAnInjectToken_IsNotBuildProp(string text)
    {
        _ = _repo.WriteSource("Directory.Build.props", TestRepo.PropsWith($"    <Foo>{text}</Foo>"));

        List<Finding> findings = Scan();

        Assert.DoesNotContain(findings, f => string.Equals(f.Path, "Directory.Build.props", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Sy11aInjectFile", "Sy11aInjectFile")]
    [InlineData("_Sy11aInjectX", "_Sy11aInjectX")]
    [InlineData("<Sy11aInjectAnything>", "Sy11aInjectAnything")]
    [InlineData("sy11a.inject", "sy11a.inject")]
    [InlineData("a Sy11aInject b", "Sy11aInject")]
    [InlineData("SY11AINJECTFILE", "SY11AINJECTFILE")]
    public void GateTokenHits_FindsTheInjectTokensAtAWordBoundary(string value, string expected) =>
        Assert.Equal<string>([expected], BuildFileXmlScanner.GateTokenHits(value), StringComparer.Ordinal);

    [Theory]
    [InlineData("sy11a-inject")]
    [InlineData("xSy11aInject")]
    [InlineData("9Sy11aInject")]
    [InlineData("x_Sy11aInjectFile")]
    public void GateTokenHits_IgnoresALookalikeAndATokenInsideAnotherIdentifier(string value) =>
        Assert.Empty(BuildFileXmlScanner.GateTokenHits(value));

    [Fact]
    public void TheInjectFilePropertyIsOnTheDisallowedList() =>
        Assert.Contains("Sy11aInjectFile", BuildFileScanner.DisallowedRepoBuildProperties);

    [Theory]
    [InlineData("Sy11aInjectFile")]
    [InlineData("Sy11aInjectAnything")]
    [InlineData("sy11ainjectfile")]
    public void IsGateElementName_CoversThePrefix(string name) =>
        Assert.True(BuildFileXmlScanner.IsGateElementName(name));
}
