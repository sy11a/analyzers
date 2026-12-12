using Microsoft.CodeAnalysis;

namespace Sy11a.Analyzers.Architecture.Rules;

// One recorded use of a namespace edge S → T: the first one by (file path, then
// position), which is where SYA0003 points (0003 "Cycles").
public sealed class EdgeUse
{
    public EdgeUse(string from, string to, string filePath, int position, Location location)
    {
        From = from ?? string.Empty;
        To = to ?? string.Empty;
        FilePath = filePath ?? string.Empty;
        Position = position;
        Location = location;
    }

    public string From { get; }

    public string To { get; }

    public string FilePath { get; }

    public int Position { get; }

    public Location Location { get; }
}
