using System.Reflection;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The property names the package location reads: every constant of the nested <c>Properties</c> type names a
/// property the build records, so the lint never asks a project for a name its record does not carry.
/// </summary>
public sealed class PackageLocationPropertiesTests
{
    [Fact]
    public void EveryPropertiesConstIsARecordedPropertyName()
    {
        Type? properties = typeof(PackageLocation).GetNestedType("Properties", BindingFlags.NonPublic | BindingFlags.Public);

        Assert.NotNull(properties);

        FieldInfo[] fields = properties.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);

        Assert.NotEmpty(fields);

        foreach (FieldInfo field in fields)
        {
            object? constant = field.GetRawConstantValue();
            string value = constant as string
                ?? throw new InvalidOperationException($"PackageLocation.Properties.{field.Name} is not a string constant.");

            Assert.True(
                ProjectPropertyNames.Expected.Contains(value, StringComparer.Ordinal),
                $"PackageLocation.Properties.{field.Name} names the property '{value}', which is not a recorded property name.");
        }
    }
}
