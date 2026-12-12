namespace Sy11a.Arch.Tests;

/// <summary>
/// A small layered solution for <c>pack</c> and <c>rules</c>: project <c>App</c> with <c>App/Code.cs</c> (file-scoped namespace <c>App.Domain.Orders</c>),
/// a layer <c>Domain</c> (<c>App.Domain.*</c>) that may use <c>Shared</c> and, as debt, <c>Legacy</c>, and a <c>metric_debt</c> entry for a method of <c>Code.cs</c>.
/// </summary>
public static class PackFixture
{
    public const string Manifest =
        "version: 1\n"
        + "layers:\n"
        + "  Domain:\n"
        + "    namespaces: [\"App.Domain.*\"]\n"
        + "  Shared:\n"
        + "    namespaces: [\"App.Shared\"]\n"
        + "  Legacy:\n"
        + "    namespaces: [\"App.Legacy\"]\n"
        + "rules:\n"
        + "  - from: Domain\n"
        + "    to: [Shared]\n"
        + "    principle: layering\n"
        + "  - from: Domain\n"
        + "    to: [Legacy]\n"
        + "    principle: migration\n"
        + "    debt: true\n"
        + "    reason: \"old billing\"\n"
        + "metric_debt:\n"
        + "  - project: \"App\"\n"
        + "    symbol: \"M:App.Domain.Orders.Order.Validate(System.Int32)\"\n"
        + "    cyclomatic_complexity: 31\n"
        + "  - project: \"App\"\n"
        + "    symbol: \"M:App.Shared.Money.Other\"\n"
        + "    cyclomatic_complexity: 40\n";

    public const string Code =
        "namespace App.Domain.Orders;\n"
        + "\n"
        + "public class Order\n"
        + "{\n"
        + "    public int Validate(int x) { return x; }\n"
        + "}\n";

    private const string Other =
        "namespace App.Shared { public class Money { public int Other() { return 1; } } }\n"
        + "namespace App.Legacy { public class Old { } }\n";

    /// <summary>
    /// Writes the fixture; returns the solution path. <c>Other/Stray.cs</c> lies outside every project.
    /// </summary>
    internal static string Create(TempDirectory directory)
    {
        string solution = ReportFixtures.SingleProject(directory, Manifest, Code);
        _ = directory.WriteFile("App/Other.cs", Other);
        _ = directory.WriteFile("Other/Stray.cs", "namespace Stray { public class S { } }\n");
        return solution;
    }
}
