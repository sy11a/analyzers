namespace Chained;

public sealed class Chain
{
    private readonly string _text;

    public Chain(string text) => _text = text;

    public int Length() => _text.Length;

    public int Twice(int value) => value * 2;
}
