namespace LegacyApp;

public sealed class Counter
{
    private int _value;

    public int Next()
    {
        _value++;
        return _value;
    }

#pragma warning disable CA1822
    // Pre-existing finding: this method does not use the instance (CA1822).
    public int Zero() => 0;
#pragma warning restore CA1822

    // Case 03 edits this comment line only.
    public int Current() => _value;
}
