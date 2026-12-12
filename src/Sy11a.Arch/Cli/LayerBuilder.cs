using System.Globalization;

namespace Sy11a.Arch.Cli;

// One layer per source namespace, with the global namespace as `global`.
internal static class LayerBuilder
{
    public static IReadOnlyList<LayerSpec> Build(SortedSet<string> layerNamespaces)
    {
        ArgumentNullException.ThrowIfNull(layerNamespaces);

        List<LayerSpec> layers = [];
        HashSet<string> used = [with(StringComparer.Ordinal)];

        foreach (string ns in layerNamespaces)
        {
            string baseName = string.IsNullOrEmpty(ns) ? "global" : ns.Replace('.', '-');
            string layerName = baseName;
            for (int suffix = 2; used.Contains(layerName); suffix++)
            {
                layerName = baseName + "-" + suffix.ToString(CultureInfo.InvariantCulture);
            }

            _ = used.Add(layerName);
            layers.Add(new LayerSpec(layerName, ns));
        }

        return layers;
    }
}
