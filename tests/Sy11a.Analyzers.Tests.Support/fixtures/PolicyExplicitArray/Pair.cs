using System;

[assembly: CLSCompliant(false)]

namespace PolicyExplicitArray;

public static class Pair
{
    public static string[] Of(string a, string b) => new string[] { a, b };
}
