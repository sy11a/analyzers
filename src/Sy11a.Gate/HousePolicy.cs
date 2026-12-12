using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Sy11a.Gate;

// Reader for the package's production globalconfig (0006 R-033, #534):
// the option values the running engine ships, embedded so the census
// draft uses the same bytes Sy11a.Analyzers does. The census draft
// uses it to leave out options equal to the policy: an option that
// matches the house value carries no information and would otherwise
// pad the draft with every setting the package already pins.
public sealed class HousePolicy
{
    private const string EmbeddedResourceName = "Sy11a.Gate.Sy11a.Analyzers.globalconfig";

    // Parsed once, on first use, from the bytes embedded at build time;
    // the once-only guarantee (`ExecutionAndPublication`) is the helper's.
    private static readonly Lazy<HousePolicy> _embedded = EmbeddedPolicyFile.Singleton(EmbeddedResourceName, static text => Parse(text));

    private readonly Dictionary<string, string> _values;

    private HousePolicy(Dictionary<string, string> values) => _values = values;

    // The policy file shipped inside this assembly (0006 R-033, #534).
    public static HousePolicy Embedded => _embedded.Value;

    public static HousePolicy Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        // Keys are case-insensitive: editorconfig treats `dotnet_style_*`
        // and `DOTNET_STYLE_*` as the same setting, so the policy has to.
        Dictionary<string, string> values = [with(StringComparer.OrdinalIgnoreCase)];
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            // editorconfig comments start with `#` or `;`; blank lines
            // carry no setting. The trim also drops any trailing `\r`
            // the file picked up from CRLF endings on Windows.
            string line = lines[i].Trim();
            if (line.Length is 0 || line[0] is '#' or ';')
            {
                continue;
            }

            // Split at the FIRST `=`: a setting is `key = value`, both
            // sides trimmed; editorconfig treats the value verbatim.
            int equals = line.IndexOf('=', StringComparison.Ordinal);
            if (equals < 0)
            {
                throw new InvalidDataException(
                    "House policy line " + (i + 1).ToString(CultureInfo.InvariantCulture)
                    + " has no '=': '" + line + "'.");
            }

            string key = line[..equals].Trim();
            string value = line[(equals + 1)..].Trim();
            // editorconfig: last write wins, so a later setting for the
            // same key overwrites the earlier one. Using the indexer
            // (not `Add`) is what gives "last wins" over "fail".
            values[key] = value;
        }

        return new HousePolicy(values);
    }

    public bool TryGet(string key, [NotNullWhen(true)] out string? value)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _values.TryGetValue(key, out value);
    }
}