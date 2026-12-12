using System;

[assembly: CLSCompliant(false)]

namespace PolicyCollectionExpression;

public static class Pair
{
    public static string[] Of(string a, string b) => [a, b];
}
