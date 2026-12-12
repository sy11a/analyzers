namespace Xunit3PublicTypesNotSuppressed;

[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class TypeHintAttribute(Type type) : Attribute
{
    public Type Type { get; } = type;
}
