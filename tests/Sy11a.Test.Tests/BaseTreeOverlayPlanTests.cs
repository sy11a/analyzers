using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class BaseTreeOverlayPlanTests
{
    private static readonly string[] _projects = ["src/Sy11a.Analyzers", "src/Sy11a.Analyzers.Tests", "tests/Support", "src/Lib"];
    private static readonly string[] _production = ["src/Sy11a.Analyzers", "src/Lib"];

    private static BaseTreeOverlayPlan Build(params string[] changed) => BaseTreeOverlayPlan.Build(changed, _projects, _production);

    [Fact]
    public void AChangedFileInAProductionProject_StaysAtItsBaseVersion()
    {
        BaseTreeOverlayPlan plan = Build("src/Sy11a.Analyzers/Rule.cs", "src/Lib/Calculator.cs");

        Assert.Empty(plan.HeadPaths);
        Assert.Empty(plan.Refused);
    }

    [Fact]
    public void TheGlobalConfigInsideAProductionProject_StaysAtItsBaseVersion()
    {
        BaseTreeOverlayPlan plan = Build("src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.globalconfig");

        Assert.Empty(plan.HeadPaths);
    }

    [Theory]
    [InlineData("src/Sy11a.Analyzers.Tests/RuleTests.cs")]
    [InlineData("tests/Support/Helper.cs")]
    [InlineData("Directory.Packages.props")]
    [InlineData("Directory.Build.props")]
    [InlineData("global.json")]
    [InlineData("Gate.slnx")]
    [InlineData("nuget.config")]
    [InlineData("docs/fixtures/sample.txt")]
    public void EveryOtherChangedPath_ComesFromTheHead(string path)
    {
        BaseTreeOverlayPlan plan = Build(path);

        Assert.Equal([path], plan.HeadPaths);
    }

    [Fact]
    public void ADeeperTestProjectInsideAProductionDirectory_ComesFromTheHead()
    {
        string[] projects = [.. _projects, "src/Lib/Lib.Tests"];

        BaseTreeOverlayPlan plan = BaseTreeOverlayPlan.Build(["src/Lib/Lib.Tests/CalcTests.cs", "src/Lib/Calculator.cs"], projects, _production);

        Assert.Equal(["src/Lib/Lib.Tests/CalcTests.cs"], plan.HeadPaths);
    }

    [Fact]
    public void ADuplicateAndABackslashSpelling_AreOnePath()
    {
        BaseTreeOverlayPlan plan = Build("tests/Support/Helper.cs", "tests\\Support\\Helper.cs");

        Assert.Equal(["tests/Support/Helper.cs"], plan.HeadPaths);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/etc/passwd")]
    [InlineData("tests/../../outside.cs")]
    [InlineData("../outside.cs")]
    [InlineData("tests/./Helper.cs")]
    [InlineData(".git/config")]
    [InlineData("tests/.GIT/hooks/post-checkout")]
    [InlineData("tests//Helper.cs")]
    public void APathThatIsNotASafeRepositoryRelativeName_IsRefusedAndNeverLaidOver(string path)
    {
        BaseTreeOverlayPlan plan = Build(path, "tests/Support/Ok.cs");

        Assert.Equal([path], plan.Refused);
        Assert.Equal(["tests/Support/Ok.cs"], plan.HeadPaths);
    }
}
