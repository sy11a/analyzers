using System.Diagnostics.CodeAnalysis;

namespace Fixture;

internal sealed class Widget
{
#pragma warning disable CA1822
    internal int Count() => 42;
#pragma warning restore CA1822

    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Fixture.")]
    internal int Other() => 7;
}
