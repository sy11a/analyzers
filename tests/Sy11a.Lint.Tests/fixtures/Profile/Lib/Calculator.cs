using System;

[assembly: CLSCompliant(false)]

namespace Fixture.Core;

public static class Calculator
{
    public static int Add(int left, int right) => left + right;
}
