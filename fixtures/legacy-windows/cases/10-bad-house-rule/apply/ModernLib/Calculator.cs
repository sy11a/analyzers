namespace ModernLib;

public sealed class Calculator
{
    private readonly int _offset;

    public Calculator(int offset) => _offset = offset;

    // edited so the tree is not clean
    public int Add(int value) => value + _offset;
}
