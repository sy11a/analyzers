namespace Sy11aTemplateNamespace;

public sealed record Sy11aValueObjectName : IValueObject
{
    public string Value { get; }

    private Sy11aValueObjectName(string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        Value = value;
    }

    public static Sy11aValueObjectName Create(string value) => new(value);
}
