using System;

[assembly: CLSCompliant(false)]

namespace ViolationSdk;

public class Greeter
{
    // CA1822: member does not access instance data and can be marked static.
    public string Hello() => "hello";
}
