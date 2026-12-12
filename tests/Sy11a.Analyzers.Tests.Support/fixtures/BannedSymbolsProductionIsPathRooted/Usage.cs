[assembly: CLSCompliant(false)]

namespace BannedSymbolsProductionIsPathRooted;

public static class Usage
{
    public static bool IsRooted(string path) => Path.IsPathRooted(path);
}
