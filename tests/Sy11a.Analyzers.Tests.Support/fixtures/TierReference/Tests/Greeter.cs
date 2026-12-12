[assembly: CLSCompliant(false)]

namespace Tests;

public static class Greeter
{
    public static string Hello() => Support.Greeter.Hello();
}
