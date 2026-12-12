using System.Globalization;
using System.Text;
using Sy11a.Metrics;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// Generates sources whose metric values are known: each generator is calibrated against <c>Sy11a.Metrics</c> on the same
/// compilation, so the value of the subject is the requested one whatever the constant offsets of the metric are. The
/// <c>tag</c> gives each subject a namespace of its own, so several fit in one compilation.
/// </summary>
internal static class MetricSubjects
{
    private const int MaxStatements = 8000;

    public static MetricSubject Complexity(int cyclomaticComplexity, string tag = "")
        => Calibrated(ifs => ComplexityOf(ifs, tag), data => data.CyclomaticComplexity, cyclomaticComplexity);

    public static MetricSubject Depth(int depthOfInheritance, string tag = "")
        => Calibrated(length => DepthOf(length, tag), data => data.DepthOfInheritance, depthOfInheritance);

    public static MetricSubject TypeCoupling(int coupling, string tag = "")
        => Calibrated(count => TypeCouplingOf(count, tag), data => data.CoupledNamedTypes.Count, coupling);

    public static MetricSubject MethodCoupling(int coupling, string tag = "")
        => CoupledMember(coupling, tag, "M", "M()", count => "public void M() { " + Locals(count) + " }");

    public static MetricSubject PropertyCoupling(int coupling, string tag = "")
        => CoupledMember(coupling, tag, "Prop", "Prop", count => "public object Prop { get { " + Locals(count) + " return null; } }", "P:");

    public static MetricSubject FieldCoupling(int coupling, string tag = "")
        => CoupledMember(coupling, tag, "Fld", "Fld", count => "public object Fld = new object[] { " + Creations(count) + " };", "F:");

    public static MetricSubject EventCoupling(int coupling, string tag = "")
        => CoupledMember(coupling, tag, "Evt", "Evt", count => "public event System.EventHandler Evt { add { " + Locals(count) + " } remove { } }", "E:");

    /// <summary>
    /// A method of the given maintainability index: the smallest statement count that brings the index down to it.
    /// </summary>
    public static MetricSubject Maintainability(int maintainabilityIndex, string tag = "")
    {
        int low = 1;
        int high = MaxStatements;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (Measured(MaintainabilityOf(middle, tag), data => data.MaintainabilityIndex) <= maintainabilityIndex)
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        MetricSubject subject = MaintainabilityOf(low, tag);
        int actual = Measured(subject, data => data.MaintainabilityIndex)!.Value;
        return actual == maintainabilityIndex
            ? subject
            : throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"No method has a maintainability index of exactly {maintainabilityIndex}: {low} statements give {actual}."));
    }

    /// <summary>
    /// A type of three methods, each of cyclomatic complexity <paramref name="perMethod"/>: the type's own sum is over any
    /// method threshold.
    /// </summary>
    public static MetricSubject Methods(int perMethod, string tag = "")
    {
        StringBuilder source = new();
        source.Append(CultureInfo.InvariantCulture, $"namespace N{tag} {{ public class C {{");
        foreach (string name in new[] { "A", "B", "D" })
        {
            source.Append(CultureInfo.InvariantCulture, $" public void {name}(bool x) {{");
            Repeat(source, perMethod - 1, _ => " if (x) { }");
            source.Append(" }");
        }

        source.Append(" } }");
        return new MetricSubject(source.ToString(), $"T:N{tag}.C", $"N{tag}.C", "C");
    }

    public static CodeMetricData Data(MetricSubject subject)
        => MetricHarness.Measure([subject.Source], subject.DocumentationId, TestContext.Current.CancellationToken);

    // The calibration of a coupled member: the member's source is written from the count the
    // calibration settled on, so the factory takes that count.
    private static MetricSubject CoupledMember(
        int coupling, string tag, string name, string display, Func<int, string> member, string kind = "M:")
    {
        return Calibrated(
            count => MemberCouplingOf(count, tag, name, display, member(count), kind),
            data => data.CoupledNamedTypes.Count,
            coupling);
    }

    private static MetricSubject Calibrated(Func<int, MetricSubject> make, Func<CodeMetricData, int?> metric, int target)
    {
        // The metric is the size plus a constant offset of the generator: one measurement finds the offset, the second checks it.
        MetricSubject first = make(target);
        int offset = (Measured(first, metric) - target) ?? throw new InvalidOperationException($"{first.DocumentationId} has no value for the metric.");
        MetricSubject adjusted = make(Math.Max(1, target - offset));
        int actual = Measured(adjusted, metric)!.Value;
        return actual == target
            ? adjusted
            : throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"The generator does not reach a metric value of {target}: it gives {actual}."));
    }

    private static int? Measured(MetricSubject subject, Func<CodeMetricData, int?> metric) => metric(Data(subject));

    // The one construction the generators share: the namespace and the class head, the statements the
    // generator writes, the closing text and the identity of the subject. The generators keep their own
    // data; the shape around them is one.
    private static MetricSubject Subject(
        string tag,
        string head,
        Action<StringBuilder> body,
        string closing,
        string documentationId,
        string displayId,
        string name)
    {
        StringBuilder source = new();
        source.Append(CultureInfo.InvariantCulture, $"namespace N{tag} {{ {head}");
        body(source);
        source.Append(closing);
        return new MetricSubject(source.ToString(), documentationId, displayId, name);
    }

    // The same text, count times, in the source.
    private static void Repeat(StringBuilder source, int count, Func<int, string> text)
    {
        for (int i = 0; i < count; i++)
        {
            source.Append(text(i));
        }
    }

    // The repeated text as one string: the builder the repetition writes into.
    private static string RepeatedText(int count, Func<int, string> text)
    {
        StringBuilder source = new();
        Repeat(source, count, text);
        return source.ToString();
    }

    private static MetricSubject ComplexityOf(int ifs, string tag)
    {
        return Subject(
            tag,
            "public class C { public void M(bool x) {",
            source => Repeat(source, ifs, _ => " if (x) { }"),
            " } } }",
            $"M:N{tag}.C.M(System.Boolean)",
            $"N{tag}.C.M(bool)",
            "M");
    }

    private static MetricSubject MaintainabilityOf(int statements, string tag)
    {
        return Subject(
            tag,
            "public class C { public int M(int p) {",
            source => Repeat(source, statements, i => string.Create(CultureInfo.InvariantCulture, $" int v{i} = p * {i} + (p - {i}) / 3;")),
            " return p; } } }",
            $"M:N{tag}.C.M(System.Int32)",
            $"N{tag}.C.M(int)",
            "M");
    }

    private static MetricSubject DepthOf(int length, string tag)
    {
        string leaf = "B" + (length - 1).ToString(CultureInfo.InvariantCulture);
        return Subject(
            tag,
            "public class B0 { }",
            source =>
            {
                for (int i = 1; i < length; i++)
                {
                    string body = i == length - 1 ? " public void M() { }" : string.Empty;
                    source.Append(CultureInfo.InvariantCulture, $" public class B{i} : B{i - 1} {{{body} }}");
                }
            },
            " }",
            $"T:N{tag}.{leaf}",
            $"N{tag}.{leaf}",
            leaf);
    }

    private static MetricSubject TypeCouplingOf(int count, string tag)
    {
        return Subject(
            tag,
            Pool(count) + " public class Holder {",
            source => Repeat(source, count, i => string.Create(CultureInfo.InvariantCulture, $" public P{i} F{i};")),
            " } }",
            $"T:N{tag}.Holder",
            $"N{tag}.Holder",
            "Holder");
    }

    private static MetricSubject MemberCouplingOf(int count, string tag, string name, string display, string member, string kind)
    {
        string source = $"namespace N{tag} {{ {Pool(count)} public class Host {{ {member} }} }}";
        return new MetricSubject(source, $"{kind}N{tag}.Host.{name}", $"N{tag}.Host.{display}", name);
    }

    private static string Pool(int count)
        => RepeatedText(count, i => string.Create(CultureInfo.InvariantCulture, $"public class P{i} {{ }} "));

    private static string Locals(int count)
        => RepeatedText(count, i => string.Create(CultureInfo.InvariantCulture, $"P{i} a{i} = null; "));

    private static string Creations(int count)
        => string.Join(", ", Enumerable.Range(0, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"new P{i}()")));
}
