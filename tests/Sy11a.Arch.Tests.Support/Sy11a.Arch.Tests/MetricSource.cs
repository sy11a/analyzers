using System.Globalization;

namespace Sy11a.Arch.Tests;

/// <summary>
/// Builds <c>Shop.Web.C</c> sources whose methods have an exact cyclomatic complexity (<c>branches + 1</c>), one statement per line,
/// for the metric no-growth tests of <c>check --changed --workspace</c>.
/// </summary>
public static class MetricSource
{
    public const string Manifest =
        "version: 1\n"
        + "layers:\n"
        + "  Web:\n"
        + "    namespaces: [\"Shop.Web\"]\n"
        + "rules:\n"
        + "  - from: Web\n"
        + "    to: [\"@dotnet-core\"]\n"
        + "    principle: p\n";

    /// <summary>
    /// <paramref name="count"/> lines <c>if (x == i) { y++; }</c>, each adding 1 to the complexity.
    /// </summary>
    public static string Branches(int count)
        => string.Concat(Enumerable.Range(1, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"            if (x == {i}) {{ y++; }}\n")));

    /// <summary>
    /// <paramref name="count"/> straight-line statements; they add nothing to the complexity and lower the maintainability index.
    /// </summary>
    public static string Statements(int count)
        => string.Concat(Enumerable.Range(1, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"            y = y * {i + 1} + {i} - y / {i + 3};\n")));

    /// <summary>
    /// <paramref name="count"/> locals of <c>T1</c> to <c>Tn</c> (see <see cref="Types"/>), each adding one coupled type.
    /// </summary>
    public static string Coupling(int count)
        => string.Concat(Enumerable.Range(1, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"            object o{i} = new T{i}();\n")));

    public static string Types(int count)
    {
        string classes = string.Concat(Enumerable.Range(1, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"    public class T{i}\n    {{\n    }}\n")));
        return "namespace Shop.Web\n{\n" + classes + "}\n";
    }

    /// <summary>
    /// A method of complexity <c>branches + 1</c>; <paramref name="body"/> is put before the branches.
    /// </summary>
    public static string Method(string name, int branches, string parameters = "int x", string body = "")
        => $"        public int {name}({parameters})\n        {{\n            int y = 0;\n{body}{Branches(branches)}            return y;\n        }}\n";

    /// <summary>
    /// An expression-bodied property <c>P</c> of 16 chained conditionals (complexity 17) ending in <paramref name="last"/>.
    /// </summary>
    public static string Getter(string last)
    {
        string conditions = string.Concat(Enumerable.Range(1, 16).Select(i => string.Create(CultureInfo.InvariantCulture, $"X == {i} ? {i} : ")));
        return "        public int X;\n        public int P => " + conditions + last + ";\n";
    }

    public static string Class(params string[] members)
        => "namespace Shop.Web\n{\n    public class C\n    {\n" + string.Concat(members) + "    }\n}\n";
}
