using FluentAssertions;

[assembly: CLSCompliant(false)]

namespace BannedSymbolsExtensionMember;

public static class Usage
{
    public static object Check(object value) => value.Should();
}
