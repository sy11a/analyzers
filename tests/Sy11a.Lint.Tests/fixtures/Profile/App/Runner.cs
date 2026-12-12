using System;
using Fixture.Core;

[assembly: CLSCompliant(false)]

namespace App;

public static class Runner
{
    public static int Run() => Calculator.Add(1, 2);
}
