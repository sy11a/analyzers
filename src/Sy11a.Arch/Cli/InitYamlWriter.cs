using System.Text;

namespace Sy11a.Arch.Cli;

// Hand-rolled YAML writer for `init`. YamlDotNet would do, but the
// writer is small and the schema is fixed; a custom writer is easier to
// audit and to keep deterministic than a serializer's defaults
// (case 0004 Shape 4 step 7). Scalars are double-quoted with `\\` and
// `"` escaped, except integer metric values (which YAML reads as plain
// numbers) and the layer / rule keys (which never need quoting under
// the manifest's naming rules).
internal static class InitYamlWriter
{
    public static string Write(InitDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);

        StringBuilder builder = new();
        _ = builder.Append("# Drafted by sy11a-arch init: every observed edge is allowed. Structure it into modules, layers and rules\n");
        _ = builder.Append("# (case 0003 R-071) before it is merged.\n");
        _ = builder.Append("version: 1\n");

        AppendLayers(builder, draft);
        AppendRules(builder, draft);
        AppendMetricDebt(builder, draft);

        return builder.ToString();
    }

    private static void AppendLayers(StringBuilder builder, InitDraft draft)
    {
        if (draft.Layers.Count is 0)
        {
            return;
        }

        _ = builder.Append("layers:\n");
        foreach (LayerSpec layer in draft.Layers.OrderBy(static l => l.Name, StringComparer.Ordinal))
        {
            _ = builder.Append(Indent(2)).Append(layer.Name).Append(":\n");
            _ = builder.Append(Indent(4)).Append("namespaces: [").Append(EscapeScalar(NamespacePatternText(layer.Namespace))).Append("]\n");
        }
    }

    private static void AppendRules(StringBuilder builder, InitDraft draft)
    {
        if (draft.Rules.Count is 0)
        {
            _ = builder.Append("rules: []\n");
            return;
        }

        _ = builder.Append("rules:\n");
        // Deterministic order: From asc, then ordinary before debt (so the
        // ordinary rule comes first and the debt rule that supersedes its
        // cycle targets follows). Two rules with the same From and Debt
        // break their tie by the first target, so the drafter's per-layer
        // ordering survives.
        foreach (RuleSpec rule in draft.Rules
            .OrderBy(static r => r.From, StringComparer.Ordinal)
            .ThenBy(static r => r.Debt ? 1 : 0)
            .ThenBy(static r => r.To.Count > 0 ? r.To[0] : string.Empty, StringComparer.Ordinal))
        {
            _ = builder.Append(Indent(2)).Append("- from: ").Append(EscapeScalar(rule.From)).Append('\n');
            _ = builder.Append(Indent(4)).Append("to: [");
            bool first = true;
            foreach (string target in rule.To)
            {
                if (!first)
                {
                    _ = builder.Append(", ");
                }

                _ = builder.Append(EscapeScalar(target));
                first = false;
            }

            _ = builder.Append("]\n");
            _ = builder.Append(Indent(4)).Append("principle: ").Append(EscapeScalar("observed")).Append('\n');
            if (rule.Debt)
            {
                _ = builder.Append(Indent(4)).Append("debt: true\n");
                _ = builder.Append(Indent(4)).Append("reason: ").Append(EscapeScalar(rule.Reason ?? string.Empty)).Append('\n');
            }
        }
    }

    private static void AppendMetricDebt(StringBuilder builder, InitDraft draft)
    {
        if (draft.MetricDebt.Count is 0)
        {
            return;
        }

        MetricDebtYamlFormat.AppendBlock(builder, draft.MetricDebt, "\n");
    }

    private static string Indent(int level) => new(' ', level);

    private static string NamespacePatternText(string ns) => string.IsNullOrEmpty(ns) ? "<global>" : ns;

    private static string EscapeScalar(string value)
    {
        StringBuilder builder = new(value.Length + 2);
        _ = builder.Append('"');
        foreach (char c in value)
        {
            if (c is '\\' or '"')
            {
                _ = builder.Append('\\');
            }

            _ = builder.Append(c);
        }

        _ = builder.Append('"');
        return builder.ToString();
    }
}
