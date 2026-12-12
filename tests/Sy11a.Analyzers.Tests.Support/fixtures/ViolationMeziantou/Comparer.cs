using System;
using System.Collections.Generic;

[assembly: CLSCompliant(false)]

namespace ViolationMeziantou;

public static class Comparer
{
    // MA0002: a Dictionary<string, T> without an IEqualityComparer<string>.
    public static int CountEntries()
    {
        var entries = new Dictionary<string, int>();
        return entries.Count;
    }
}
