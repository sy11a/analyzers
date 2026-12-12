namespace ModernLib;

public sealed class Calculator
{
    private readonly int _offset;

    public Calculator(int offset) => _offset = offset;

    public int Add(int value) => value + _offset;

    public int Twice(int value) => value * 2;
}
