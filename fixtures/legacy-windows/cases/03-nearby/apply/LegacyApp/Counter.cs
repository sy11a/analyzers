namespace LegacyApp;

public sealed class Counter
{
    private int _value;

    public int Next()
    {
        _value++;
        return _value;
    }

    // Pre-existing finding: this method does not use the instance (CA1822).
    public int Zero() => 0;

    // Case 03 edited this comment line only.
    public int Current() => _value;
}
