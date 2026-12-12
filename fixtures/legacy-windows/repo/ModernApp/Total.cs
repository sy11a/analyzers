using ModernLib;

namespace ModernApp;

public static class Total
{
    public static int OfTwo(int left, int right) => new Calculator(left).Add(right);
}
