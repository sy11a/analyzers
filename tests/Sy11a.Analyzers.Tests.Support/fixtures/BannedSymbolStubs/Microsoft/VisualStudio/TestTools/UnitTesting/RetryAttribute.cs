namespace Microsoft.VisualStudio.TestTools.UnitTesting;

[AttributeUsage(AttributeTargets.Method)]
public sealed class RetryAttribute(int count) : Attribute
{
    public int Count { get; } = count;
}
