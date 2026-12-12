namespace Sy11a.Arch.Tests;

/// <summary>
/// The on-disk solutions of the MSBuild tests: a <c>.slnx</c>, a library <c>App</c> and a test project <c>App.Tests</c>
/// (<c>IsTestProject</c>), nothing but the SDK, so that restore works offline. Every directory is outside any git repository.
/// </summary>
public static class FixtureSolutions
{
    private const string AppProject = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <Nullable>enable</Nullable>
            <ImplicitUsings>disable</ImplicitUsings>
          </PropertyGroup>
        </Project>
        """;

    // The package of the analyzers makes IsTestProject visible to the compiler (CompilerVisibleProperty); a bare fixture does it itself.
    private const string TestProject = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <Nullable>enable</Nullable>
            <ImplicitUsings>disable</ImplicitUsings>
            <IsTestProject>true</IsTestProject>
          </PropertyGroup>
          <ItemGroup>
            <CompilerVisibleProperty Include="IsTestProject" />
            <ProjectReference Include="../App/App.csproj" />
          </ItemGroup>
        </Project>
        """;

    private const string Solution = """
        <Solution>
          <Project Path="App/App.csproj" />
          <Project Path="App.Tests/App.Tests.csproj" />
        </Solution>
        """;

    private const string DraftHeader =
        "# Drafted by sy11a-arch init: every observed edge is allowed. Structure it into modules, layers and rules\n"
        + "# (case 0003 R-071) before it is merged.\n";

    public const string LayeredDraftYaml = DraftHeader
        + "version: 1\n"
        + "layers:\n"
        + "  App-Domain:\n"
        + "    namespaces: [\"App.Domain\"]\n"
        + "  App-Shared:\n"
        + "    namespaces: [\"App.Shared\"]\n"
        + "rules:\n"
        + "  - from: \"App-Domain\"\n"
        + "    to: [\"@dotnet-core\", \"App-Shared\"]\n"
        + "    principle: \"observed\"\n"
        + "  - from: \"App-Shared\"\n"
        + "    to: [\"@dotnet-core\"]\n"
        + "    principle: \"observed\"\n"
        + "metric_debt:\n"
        + "  - project: \"App\"\n"
        + "    symbol: \"M:App.Domain.Order.Validate(System.Int32)\"\n"
        + "    cyclomatic_complexity: 31\n"
        + "  - project: \"App.Tests\"\n"
        + "    symbol: \"M:App.Tests.OrderTests.Slow(System.Int32)\"\n"
        + "    cyclomatic_complexity: 31\n";

    public const string BigMethodThreshold = "M:App.Domain.Order.Validate(System.Int32)";

    /// <summary>
    /// A layered solution: <c>App.Domain</c> uses <c>App.Shared</c> and <c>@dotnet-core</c>; a method in each project is over the threshold.
    /// </summary>
    internal static string Layered(TempDirectory directory)
    {
        _ = directory.WriteFile("App/App.csproj", AppProject);
        _ = directory.WriteFile(
            "App/Order.cs",
            "using System.Collections.Generic;\n"
            + "namespace App.Domain\n{\n"
            + "    public class Order\n    {\n"
            + "        public App.Shared.Money Total { get; set; } = new App.Shared.Money();\n\n"
            + "        public int Sum(IEnumerable<int> values)\n        {\n            int n = 0;\n            foreach (int v in values)\n            {\n                n += v;\n            }\n\n            return n;\n        }\n\n"
            + Draft.Method("Validate", 30)
            + "    }\n}\n\n"
            + "namespace App.Shared\n{\n    public class Money\n    {\n        public int Cents;\n    }\n}\n");
        _ = directory.WriteFile("App.Tests/App.Tests.csproj", TestProject);
        _ = directory.WriteFile(
            "App.Tests/OrderTests.cs",
            "namespace App.Tests\n{\n    public static class OrderTests\n    {\n        public static App.Domain.Order Made = new App.Domain.Order();\n\n"
            + Draft.Method("Slow", 30)
            + "    }\n}\n");
        return directory.WriteFile("App.slnx", Solution);
    }

    /// <summary>
    /// <see cref="Layered"/> with the manifest <c>init</c> drafts for it, under which <c>check</c> is clean.
    /// </summary>
    internal static string LayeredWithManifest(TempDirectory directory)
    {
        string solution = Layered(directory);
        _ = directory.WriteFile("architecture.yaml", LayeredDraftYaml);
        return solution;
    }

    /// <summary>
    /// <see cref="Layered"/> whose restore plants the manifest mid-run: the load step's <c>dotnet restore</c> runs the
    /// project's target, so <c>architecture.yaml</c> appears between init's top-of-run pre-check and its write. The plant
    /// sits in the project's directory because init runs on the project, and that directory is the manifest's home for
    /// such a target (the no-<c>.git</c> fallback root of the target resolution).
    /// </summary>
    internal static string LayeredWhoseRestorePlantsTheManifest(TempDirectory directory)
    {
        string solution = Layered(directory);
        string manifest = directory.Combine("App", "architecture.yaml");
        _ = directory.WriteFile(
            "App/App.csproj",
            AppProject.Replace(
                "</Project>",
                $"  <Target Name=\"PlantTheManifest\" BeforeTargets=\"Restore\">\n    <WriteLinesToFile File=\"{manifest}\" Lines=\"planted mid-run\" Overwrite=\"true\" />\n  </Target>\n</Project>",
                StringComparison.Ordinal));
        return solution;
    }

    /// <summary>
    /// The same solution where the only use of <c>App.Other</c> by <c>App.Docs</c> is a <c>cref</c> (no documentation file is generated).
    /// </summary>
    internal static string CrefOnly(TempDirectory directory)
    {
        _ = directory.WriteFile("App/App.csproj", AppProject);
        _ = directory.WriteFile(
            "App/Docs.cs",
            "namespace App.Docs\n{\n    /// <summary>See <see cref=\"App.Other.Thing\"/>.</summary>\n    public class Holder\n    {\n    }\n}\n\n"
            + "namespace App.Other\n{\n    public class Thing\n    {\n    }\n}\n");
        _ = directory.WriteFile("App.Tests/App.Tests.csproj", TestProject);
        _ = directory.WriteFile("App.Tests/Empty.cs", "namespace App.Tests\n{\n    public static class Empty\n    {\n    }\n}\n");
        return directory.WriteFile("App.slnx", Solution);
    }

    /// <summary>
    /// The same solution with a namespace cycle <c>A, B</c>.
    /// </summary>
    internal static string Cyclic(TempDirectory directory)
    {
        _ = directory.WriteFile("App/App.csproj", AppProject);
        _ = directory.WriteFile(
            "App/Cycle.cs",
            "namespace A\n{\n    public class X\n    {\n        public B.Y Other = new B.Y();\n    }\n}\n\n"
            + "namespace B\n{\n    public class Y\n    {\n        public A.X Other = new A.X();\n    }\n}\n");
        _ = directory.WriteFile("App.Tests/App.Tests.csproj", TestProject);
        _ = directory.WriteFile("App.Tests/Empty.cs", "namespace App.Tests\n{\n    public static class Empty\n    {\n    }\n}\n");
        return directory.WriteFile("App.slnx", Solution);
    }

    /// <summary>
    /// The project kinds sy11a-arch cannot load next to a C# project (#1320): Visual Basic and F# (no language service in
    /// MSBuildWorkspace) and an unknown project type (<c>.sqlproj</c>, an extension with no language).
    /// </summary>
    public static TheoryData<string> UnloadableProjectKinds { get; } = ["vbproj", "fsproj", "sqlproj"];

    /// <summary>
    /// <c>App.csproj</c> and one project of <paramref name="kind"/> (one of <see cref="UnloadableProjectKinds"/>) in a
    /// <c>.slnx</c>: restore passes offline (the F# project turns off its implicit <c>FSharp.Core</c> package, so nothing comes
    /// from a feed), but MSBuildWorkspace cannot load the second project. Returns the solution and that project's file name.
    /// </summary>
    internal static (string Solution, string ProjectFile) WithUnloadableProject(TempDirectory directory, string kind)
    {
        // The project file's own lines after the shared target framework, and its one source file (none for the stub).
        (string project, string extra, string source, string text) = kind switch
        {
            "vbproj" => ("Legacy/Legacy.vbproj", string.Empty, "Legacy/Legacy.vb", "Public Class Legacy\nEnd Class\n"),
            "fsproj" => (
                "Lib/Lib.fsproj",
                "  <PropertyGroup>\n    <DisableImplicitFSharpCoreReference>true</DisableImplicitFSharpCoreReference>\n  </PropertyGroup>\n"
                    + "  <ItemGroup>\n    <Compile Include=\"Lib.fs\" />\n  </ItemGroup>\n",
                "Lib/Lib.fs",
                "namespace Lib\n\ntype Greeter() =\n    member _.Hello = \"hi\"\n"),
            "sqlproj" => ("Db/Db.sqlproj", string.Empty, string.Empty, string.Empty),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "not one of UnloadableProjectKinds"),
        };
        _ = directory.WriteFile("App/App.csproj", AppProject);
        _ = directory.WriteFile("App/App.cs", "namespace App\n{\n    public class Thing\n    {\n    }\n}\n");
        _ = directory.WriteFile(
            project,
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n" + extra + "</Project>\n");
        if (source.Length > 0)
        {
            _ = directory.WriteFile(source, text);
        }

        string solution = directory.WriteFile(
            "App.slnx",
            $"<Solution>\n  <Project Path=\"App/App.csproj\" />\n  <Project Path=\"{project}\" />\n</Solution>\n");
        return (solution, Path.GetFileName(project));
    }
}
