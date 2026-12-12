namespace ModernLib;

// Case 13: only this comment changes, so ModernLib is in the changed set.
public sealed class Calculator
{
    private readonly int _offset;

    public Calculator(int offset) => _offset = offset;

    public int Add(int value) => value + _offset;
}
