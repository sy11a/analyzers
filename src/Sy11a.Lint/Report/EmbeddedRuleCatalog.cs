using System.Reflection;
using Sy11a.Gate;

namespace Sy11a.Lint.Report;

internal static class EmbeddedRuleCatalog
{
    private static readonly Lazy<RuleCatalog> _loader = new(() => LoadEmbedded(), LazyThreadSafetyMode.ExecutionAndPublication);

    public static RuleCatalog Value => _loader.Value;

    private static RuleCatalog LoadEmbedded()
    {
        Assembly assembly = typeof(EmbeddedRuleCatalog).Assembly;
        using Stream stream = assembly.GetManifestResourceStream("Sy11a.Lint.rules.json")
            ?? throw new InvalidOperationException("Embedded resource 'Sy11a.Lint.rules.json' not found.");
        using StreamReader reader = new(stream);
        return RuleCatalog.Parse(reader.ReadToEnd());
    }
}