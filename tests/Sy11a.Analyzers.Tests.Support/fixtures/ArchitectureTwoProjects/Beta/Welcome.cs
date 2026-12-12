using System;

[assembly: CLSCompliant(false)]

namespace Beta;

public static class Welcome
{
    public static string Text() => Alpha.Greeter.Hello();
}
