using Sy11a.Gate.Affected;

namespace Sy11a.Gate.Tests;

/// <summary>
/// #1369: a failed graph read reports under a rule id. Every read failure is SY-GRAPH (retried once, the R-026 shape) unless it was
/// raised with an id of its own - the sandbox the read cannot run without is SY-SANDBOX, never retried - and a blank id is no id.
/// </summary>
public sealed class AffectedExceptionTests
{
    [Fact]
    public void TheRuleIdConstructor_SetsTheIdAndTheMessage()
    {
        AffectedException ex = new("bubblewrap is missing", "SY-SANDBOX");

        Assert.Equal("SY-SANDBOX", ex.RuleId);
        Assert.Equal("bubblewrap is missing", ex.Message);
        Assert.False(ex.IsGraphFailure);
        Assert.Null(ex.InnerException);
    }

    // An id spelled as the graph id is the graph failure, whichever constructor carried it.
    [Fact]
    public void TheRuleIdConstructorWithTheGraphId_IsAGraphFailure()
    {
        AffectedException ex = new("dotnet msbuild failed", AffectedException.GraphRuleId);

        Assert.True(ex.IsGraphFailure);
    }

    // The id is compared ordinally: another casing is another id.
    [Fact]
    public void AnIdInOtherCase_IsNotTheGraphFailure() =>
        Assert.False(new AffectedException("m", "sy-graph").IsGraphFailure);

    // The three constructors that carry no rule id, by number: 0 none, 1 a message, 2 a message and an inner exception.
    private static AffectedException DefaultConstructed(int constructor)
    {
        return constructor switch
        {
            0 => new AffectedException(),
            1 => new AffectedException("dotnet msbuild failed (exit 1)"),
            _ => new AffectedException("wrapped", new InvalidOperationException("inner")),
        };
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void EveryOtherConstructor_DefaultsToTheGraphId(int constructor)
    {
        AffectedException ex = DefaultConstructed(constructor);

        Assert.Equal("SY-GRAPH", ex.RuleId);
        Assert.Equal(AffectedException.GraphRuleId, ex.RuleId);
        Assert.True(ex.IsGraphFailure);
    }

    [Fact]
    public void ANullRuleId_Throws() =>
        _ = Assert.Throws<ArgumentNullException>(() => new AffectedException("m", ruleId: null!));

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t\n")]
    public void ABlankRuleId_Throws(string ruleId) =>
        _ = Assert.Throws<ArgumentException>(() => new AffectedException("m", ruleId));

    // #1388: the id a caller that reports a failed git read under its own id uses - the sandbox's id when the sandbox refused
    // the read, the caller's fallback for any other id (the graph id by default, a git id, an id of another casing).
    [Theory]
    [InlineData("SY-SANDBOX", "SY-GIT", "SY-SANDBOX")]
    [InlineData("SY-SANDBOX", "", "SY-SANDBOX")]
    [InlineData("SY-GRAPH", "SY-GIT", "SY-GIT")]
    [InlineData("SY-GIT", "", "")]
    [InlineData("sy-sandbox", "SY-GIT", "SY-GIT")]
    public void ProblemIdOr_IsTheSandboxIdForASandboxRefusalAndTheFallbackOtherwise(string ruleId, string fallback, string expected) =>
        Assert.Equal(expected, new AffectedException("m", ruleId).ProblemIdOr(fallback));

    [Fact]
    public void ProblemIdOr_OfTheDefaultGraphFailure_IsTheFallback() =>
        Assert.Equal("SY-GIT", new AffectedException("git diff failed").ProblemIdOr("SY-GIT"));

    // #1388: the constructor that carries an id and the exception the failure came from (the temp root's sandbox refusal).
    [Fact]
    public void TheRuleIdAndInnerExceptionConstructor_KeepsAllThree()
    {
        InvalidOperationException inner = new("the temp root is refused");

        AffectedException ex = new("the temp root is refused", AffectedException.SandboxRuleId, inner);

        Assert.Equal("SY-SANDBOX", ex.RuleId);
        Assert.Equal("the temp root is refused", ex.Message);
        Assert.Same(inner, ex.InnerException);
        Assert.False(ex.IsGraphFailure);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void TheRuleIdAndInnerExceptionConstructor_WithABlankId_Throws(string ruleId) =>
        _ = Assert.Throws<ArgumentException>(() => new AffectedException("m", ruleId, new InvalidOperationException("inner")));
}
