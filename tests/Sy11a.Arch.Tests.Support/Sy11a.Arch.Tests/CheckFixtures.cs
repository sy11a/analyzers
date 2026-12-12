namespace Sy11a.Arch.Tests;

/// <summary>
/// Small on-disk solutions for <c>sy11a-arch check</c>: a library <c>Core</c> and an <c>App</c> that references it unless a test says otherwise,
/// nothing but the SDK, so that restore works offline. Every directory is outside any git repository unless the fixture makes it one.
/// </summary>
public static class CheckFixtures
{
    /// <summary>
    /// A manifest that allows nothing between <c>App</c> and <c>Core</c>.
    /// </summary>
    public const string AppDoesNotUseCore =
        "version: 1\n"
        + "layers:\n"
        + "  App:\n"
        + "    namespaces: [\"App\"]\n"
        + "  Core:\n"
        + "    namespaces: [\"Core\"]\n"
        + "rules:\n"
        + "  - from: App\n"
        + "    to: [\"@dotnet-core\"]\n"
        + "    principle: p\n";

    /// <summary>
    /// A manifest that allows <c>App</c> to use <c>Core</c>.
    /// </summary>
    public const string AppUsesCore =
        "version: 1\n"
        + "layers:\n"
        + "  App:\n"
        + "    namespaces: [\"App\"]\n"
        + "  Core:\n"
        + "    namespaces: [\"Core\"]\n"
        + "rules:\n"
        + "  - from: App\n"
        + "    to: [Core, \"@dotnet-core\"]\n"
        + "    principle: p\n";

    private const string ProjectHead = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <Nullable>enable</Nullable>
            <ImplicitUsings>disable</ImplicitUsings>
          </PropertyGroup>

        """;

    /// <summary>
    /// A project file with the shared property group and <paramref name="body"/> (item groups) before the closing tag.
    /// </summary>
    internal static string Csproj(string body) => ProjectHead + body + "</Project>\n";

    /// <summary>
    /// A manifest with one layer per (name, namespace pattern) and, when <paramref name="from"/> is set, one rule that allows it to use <paramref name="to"/>.
    /// </summary>
    internal static string LayerManifest(IReadOnlyList<(string Name, string Pattern)> layers, string? from = null, IReadOnlyList<string>? to = null)
    {
        string layerText = string.Concat(layers.Select(layer => $"  {layer.Name}:\n    namespaces: [\"{layer.Pattern}\"]\n"));
        string rules = from is null
            ? "rules: []\n"
            : $"rules:\n  - from: {from}\n    to: [{string.Join(", ", to ?? [])}]\n    principle: p\n";
        return "version: 1\nlayers:\n" + layerText + rules;
    }

    /// <summary>
    /// An item group with one <c>ProjectReference</c> per include.
    /// </summary>
    internal static string ProjectReferences(params string[] includes)
        => "  <ItemGroup>\n" + string.Concat(includes.Select(include => "    <ProjectReference Include=\"" + include + "\" />\n")) + "  </ItemGroup>\n";

    private const string CoreSource = "namespace Core\n{\n    public class Engine\n    {\n    }\n}\n";

    private const string AppSource = "namespace App\n{\n    public class Thing\n    {\n        public string Name = string.Empty;\n    }\n}\n";

    private const string AppAndCore = "<Solution>\n  <Project Path=\"App/App.csproj\" />\n  <Project Path=\"Core/Core.csproj\" />\n</Solution>\n";

    private const string Ignored = "bin/\nobj/\nartifacts/\n";

    private const string Orders = "namespace Acme.Orders\n{\n    public class OrderId\n    {\n    }\n}\n";

    private const string Shipping = "namespace Acme.Shipping\n{\n    public class Label\n    {\n        public Acme.Orders.OrderId Id = new Acme.Orders.OrderId();\n    }\n}\n";

    private const string Order = "namespace Acme.Orders\n{\n    public class Order\n    {\n        public Acme.Shipping.Label Label = new Acme.Shipping.Label();\n    }\n}\n";

    private const string AcmeAllowsAcme =
        "version: 1\n"
        + "layers:\n"
        + "  Acme:\n"
        + "    namespaces: [\"Acme.*\"]\n"
        + "rules:\n"
        + "  - from: Acme\n"
        + "    to: [Acme]\n"
        + "    principle: p\n";

    /// <summary>
    /// 1-based line of the first line of <paramref name="path"/> that contains <paramref name="fragment"/>.
    /// </summary>
    public static int LineOf(string path, string fragment)
    {
        string[] lines = File.ReadAllLines(path);
        int index = Array.FindIndex(lines, line => line.Contains(fragment, StringComparison.Ordinal));
        Assert.True(index >= 0, $"{fragment} not found in {path}");
        return index + 1;
    }

    /// <summary>
    /// <c>App</c> references <c>Core</c> "for later" (S-1): the reference is declared in <c>App.csproj</c> and no type of <c>Core</c> is used.
    /// </summary>
    internal static string ReferenceForLater(TempDirectory directory, string? manifest)
    {
        WriteApp(directory, "  <ItemGroup>\n    <ProjectReference Include=\"../Core/Core.csproj\" />\n  </ItemGroup>\n");
        return WriteCoreAndSolution(directory, manifest);
    }

    /// <summary>
    /// The only <c>ProjectReference</c> of <c>App</c> is in <c>Directory.Build.props</c> (line 3).
    /// </summary>
    internal static string ReferenceInProps(TempDirectory directory, string? manifest)
    {
        _ = directory.WriteFile(
            "Directory.Build.props",
            "<Project>\n  <ItemGroup Condition=\"'$(MSBuildProjectName)' == 'App'\">\n    <ProjectReference Include=\"$(MSBuildThisFileDirectory)Core/Core.csproj\" />\n  </ItemGroup>\n</Project>\n");
        WriteApp(directory, string.Empty);
        return WriteCoreAndSolution(directory, manifest);
    }

    /// <summary>
    /// <c>App</c> references <c>Core</c> with <c>ReferenceOutputAssembly="false"</c> (a dll copied at run time, no type used).
    /// </summary>
    internal static string ReferenceWithoutOutputAssembly(TempDirectory directory, string? manifest)
    {
        WriteApp(directory, "  <ItemGroup>\n    <ProjectReference Include=\"../Core/Core.csproj\" ReferenceOutputAssembly=\"false\" />\n  </ItemGroup>\n");
        return WriteCoreAndSolution(directory, manifest);
    }

    /// <summary>
    /// <c>App.csproj</c> is not well-formed XML.
    /// </summary>
    internal static string MalformedProject(TempDirectory directory, string manifest)
    {
        _ = directory.WriteFile("App/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n");
        _ = directory.WriteFile("App/App.cs", AppSource);
        return WriteCoreAndSolution(directory, manifest);
    }

    /// <summary>
    /// A <c>global.json</c> that pins an SDK no machine has and forbids rolling forward.
    /// </summary>
    internal static string PinnedToAMissingSdk(TempDirectory directory, string manifest)
    {
        _ = directory.WriteFile("global.json", "{\n  \"sdk\": {\n    \"version\": \"9.9.999\",\n    \"rollForward\": \"disable\"\n  }\n}\n");
        WriteApp(directory, "  <ItemGroup>\n    <ProjectReference Include=\"../Core/Core.csproj\" />\n  </ItemGroup>\n");
        return WriteCoreAndSolution(directory, manifest);
    }

    /// <summary>
    /// <c>Directory.Build.props</c> sets <c>Sy11aAnalyzersVersion</c> to <paramref name="version"/>.
    /// </summary>
    internal static string WithPolicyVersion(TempDirectory directory, string version, string manifest)
    {
        _ = directory.WriteFile("Directory.Build.props", $"<Project>\n  <PropertyGroup>\n    <Sy11aAnalyzersVersion>{version}</Sy11aAnalyzersVersion>\n  </PropertyGroup>\n</Project>\n");
        return ReferenceForLater(directory, manifest);
    }

    /// <summary>
    /// A git repository with a namespace <c>Acme.Orders</c> split over <c>Contracts</c> and <c>Orders</c>, which close a cycle with <c>Acme.Shipping</c>
    /// (<c>Shipping</c>); <c>Orders</c> also references <c>Contracts</c> without using it; <c>Standalone</c> is unrelated to the others. Committed.
    /// </summary>
    internal static async Task<string> SplitNamespaceRepositoryAsync(TempDirectory directory, CancellationToken cancellationToken)
    {
        _ = directory.WriteFile(".gitignore", Ignored);
        _ = directory.WriteFile("architecture.yaml", AcmeAllowsAcme);
        _ = directory.WriteFile("Contracts/Contracts.csproj", Csproj(string.Empty));
        _ = directory.WriteFile("Contracts/OrderId.cs", Orders);
        _ = directory.WriteFile("Shipping/Shipping.csproj", Csproj(ProjectReferences("../Contracts/Contracts.csproj")));
        _ = directory.WriteFile("Shipping/Label.cs", Shipping);
        _ = directory.WriteFile(
            "Orders/Orders.csproj",
            Csproj(ProjectReferences("../Shipping/Shipping.csproj", "../Contracts/Contracts.csproj")));
        _ = directory.WriteFile("Orders/Order.cs", Order);
        _ = directory.WriteFile("Standalone/Standalone.csproj", Csproj(string.Empty));
        _ = directory.WriteFile("Standalone/Lonely.cs", "namespace Standalone\n{\n    public class Lonely\n    {\n    }\n}\n");
        string solution = directory.WriteFile(
            "Fixture.slnx",
            "<Solution>\n  <Project Path=\"Contracts/Contracts.csproj\" />\n  <Project Path=\"Shipping/Shipping.csproj\" />\n  <Project Path=\"Orders/Orders.csproj\" />\n  <Project Path=\"Standalone/Standalone.csproj\" />\n</Solution>\n");

        await ReportFixtures.GitAsync(directory, cancellationToken, "init", "-q");
        await ReportFixtures.CommitAllAsync(directory, "fixture", cancellationToken);
        return solution;
    }

    private static void WriteApp(TempDirectory directory, string items)
    {
        _ = directory.WriteFile("App/App.csproj", Csproj(items));
        _ = directory.WriteFile("App/Thing.cs", AppSource);
    }

    private static string WriteCoreAndSolution(TempDirectory directory, string? manifest)
    {
        _ = directory.WriteFile("Core/Core.csproj", Csproj(string.Empty));
        _ = directory.WriteFile("Core/Engine.cs", CoreSource);
        if (manifest is not null)
        {
            _ = directory.WriteFile("architecture.yaml", manifest);
        }

        return directory.WriteFile("Fixture.slnx", AppAndCore);
    }

    /// <summary>
    /// The 1-based line of <paramref name="content"/> that holds <paramref name="fragment"/> first; fails the test when no line does.
    /// </summary>
    public static int LineIn(string content, string fragment)
    {
        string[] lines = content.Split('\n');
        int index = Array.FindIndex(lines, line => line.Contains(fragment, StringComparison.Ordinal));
        Assert.True(index >= 0, fragment + " not found");
        return index + 1;
    }
}
