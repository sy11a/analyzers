using System;

[assembly: CLSCompliant(false)]

namespace ViolationVar;

public static class Counter
{
    public static int Next()
    {
        // IDE0008: the policy requires explicit types.
        var x = 1;
        return x;
    }
}
