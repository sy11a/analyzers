namespace Sy11a.Gate.Variants.Tests;

public sealed class AccessibilityModifiersCounterTests
{
    private static readonly AccessibilityModifiersCounter _counter = new();

    [Theory]
    [InlineData("internal class C { }", "explicit|C")]
    [InlineData("class C { }", "implicit|C")]
    [InlineData("internal static class C { }", "explicit|C")]
    [InlineData("internal struct S { }", "explicit|S")]
    [InlineData("struct S { }", "implicit|S")]
    [InlineData("interface I { }", "implicit|I")]
    [InlineData("internal interface I { }", "explicit|I")]
    [InlineData("enum E { A }", "implicit|E")]
    [InlineData("internal enum E { A }", "explicit|E")]
    [InlineData("namespace N { internal class C { } }", "explicit|C")]
    [InlineData("namespace N; class C { }", "implicit|C")]
    public void Counts_TopLevelTypes_ByTheInternalDefault(string source, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, source));

    [Theory]
    [InlineData("public class C { }")]
    [InlineData("public static class C { }")]
    [InlineData("public interface I { }")]
    [InlineData("namespace N { public class C { } }")]
    public void YieldsNoSite_ForAPublicTopLevelType(string source)
        => Assert.Empty(Probe.Sites(_counter, source));

    [Theory]
    [InlineData("class C { private class D { } }", "implicit|C explicit|D")]
    [InlineData("class C { class D { } }", "implicit|C implicit|D")]
    [InlineData("public class C { private struct D { } }", "explicit|D")]
    [InlineData("public class C { private enum E { A } }", "explicit|E")]
    [InlineData("public class C { enum E { A } }", "implicit|E")]
    [InlineData("public class C { private interface I { } }", "explicit|I")]
    [InlineData("public class C { private int _f; }", "explicit|_f")]
    [InlineData("public class C { int _f; }", "implicit|_f")]
    [InlineData("public class C { private void M() { } }", "explicit|M")]
    [InlineData("public class C { void M() { } }", "implicit|M")]
    [InlineData("public class C { private int P { get; } }", "explicit|P")]
    [InlineData("public class C { int P { get; } }", "implicit|P")]
    [InlineData("public class C { private int this[int i] => i; }", "explicit|this")]
    [InlineData("public class C { int this[int i] => i; }", "implicit|this")]
    [InlineData("public class C { private event System.Action E; }", "explicit|E")]
    [InlineData("public class C { event System.Action E; }", "implicit|E")]
    [InlineData("public class C { private event System.Action E { add { } remove { } } }", "explicit|E")]
    [InlineData("public class C { event System.Action E { add { } remove { } } }", "implicit|E")]
    [InlineData("public class C { private C() { } }", "explicit|C")]
    [InlineData("public class C { C() { } }", "implicit|C")]
    public void Counts_NestedTypesAndMembers_ByThePrivateDefault(string source, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, source));

    [Theory]
    [InlineData("public")]
    [InlineData("internal")]
    [InlineData("protected")]
    [InlineData("protected internal")]
    [InlineData("private protected")]
    public void YieldsNoSite_ForANestedTypeOrMember_WithAnotherAccessibility(string modifier)
    {
        Assert.Empty(Probe.Sites(_counter, $"public class C {{ {modifier} int F; }}"));
        Assert.Empty(Probe.Sites(_counter, $"public class C {{ {modifier} void M() {{ }} }}"));
        Assert.Empty(Probe.Sites(_counter, $"public class C {{ {modifier} int P {{ get; }} }}"));
        Assert.Empty(Probe.Sites(_counter, $"public class C {{ {modifier} class D {{ }} }}"));
        Assert.Empty(Probe.Sites(_counter, $"public class C {{ {modifier} C() {{ }} }}"));
    }

    [Theory]
    [InlineData("public class C { private static readonly int _f = 1; }", "explicit|_f")]
    [InlineData("public class C { static readonly int _f = 1; }", "implicit|_f")]
    [InlineData("public class C { private async System.Threading.Tasks.Task M() => await System.Threading.Tasks.Task.CompletedTask; }", "explicit|M")]
    [InlineData("public class C { private static void M() { } }", "explicit|M")]
    [InlineData("public class C { static void M() { } }", "implicit|M")]
    public void IgnoresOtherModifiers(string source, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, source));

    [Theory]
    [InlineData("partial class C { }")]
    [InlineData("internal partial class C { }")]
    [InlineData("public partial class C { }")]
    [InlineData("public partial struct S { }")]
    [InlineData("public partial interface I { }")]
    [InlineData("public partial record R;")]
    [InlineData("public partial class C { private partial class D { } }")]
    [InlineData("public partial class C { partial void M(); }")]
    [InlineData("public partial class C { private partial void M(); }")]
    [InlineData("public partial class C { partial void M() { } }")]
    [InlineData("public partial class C { private partial int P { get; } }")]
    [InlineData("public partial class C { partial int P { get; } }")]
    [InlineData("public partial class C { partial event System.Action E; }")]
    [InlineData("public partial class C { private partial event System.Action E; }")]
    [InlineData("public partial class C { partial C(); }")]
    [InlineData("public partial class C { private partial C(); }")]
    public void YieldsNoSite_ForPartialDeclarations(string source)
        => Assert.Empty(Probe.Sites(_counter, source));

    [Theory]
    [InlineData("file class C { }")]
    [InlineData("file struct S { }")]
    [InlineData("file interface I { }")]
    [InlineData("file enum E { A }")]
    [InlineData("file record R;")]
    [InlineData("file delegate void D();")]
    public void YieldsNoSite_ForAFileLocalType(string source)
        => Assert.Empty(Probe.Sites(_counter, source));

    [Theory]
    [InlineData("public interface I { void M(); }")]
    [InlineData("public interface I { int P { get; } }")]
    [InlineData("public interface I { int this[int i] { get; } }")]
    [InlineData("public interface I { event System.Action E; }")]
    [InlineData("public interface I { private void M() { } }")]
    [InlineData("public interface I { class D { } }")]
    [InlineData("public interface I { private class D { } }")]
    [InlineData("public interface I { struct S { } }")]
    [InlineData("public interface I { enum E { A } }")]
    [InlineData("public interface I { interface J { } }")]
    [InlineData("public interface I { delegate void D(); }")]
    [InlineData("public interface I { private delegate void D(); }")]
    [InlineData("public interface I { static int F; }")]
    public void YieldsNoSite_ForMembersOfAnInterface_AndTypesNestedInOne(string source)
        => Assert.Empty(Probe.Sites(_counter, source));

    [Theory]
    [InlineData("public class C : I { void I.M() { } }")]
    [InlineData("public class C : I { int I.P { get => 0; } }")]
    [InlineData("public class C : I { int I.this[int i] => i; }")]
    [InlineData("public class C : I { event System.Action I.E { add { } remove { } } }")]
    [InlineData("public class C : I { private void I.M() { } }")]
    public void YieldsNoSite_ForAnExplicitInterfaceImplementation(string source)
        => Assert.Empty(Probe.Sites(_counter, source));

    [Theory]
    [InlineData("public class C { static C() { } }")]
    [InlineData("public class C { ~C() { } }")]
    [InlineData("public class C { public static C operator +(C a, C b) => a; }")]
    [InlineData("public class C { static C operator -(C a, C b) => a; }")]
    [InlineData("public class C { public static implicit operator int(C c) => 0; }")]
    [InlineData("public class C { static explicit operator int(C c) => 0; }")]
    public void YieldsNoSite_ForStaticConstructorsDestructorsOperatorsAndConversions(string source)
        => Assert.Empty(Probe.Sites(_counter, source));

    [Fact]
    public void CountsTheEnumItself_ButNotItsMembers()
        => Assert.Equal("explicit|E", Probe.Joined(_counter, "internal enum E { A, B = 2 }"));

    [Fact]
    public void CountsTheEnclosingMethod_ButNotLocalFunctions()
        => Assert.Equal("implicit|M", Probe.Joined(_counter, "public class C { void M() { void Local() { } static void Other() { } } }"));

    [Theory]
    [InlineData("internal record R;", "explicit|R")]
    [InlineData("record R;", "implicit|R")]
    [InlineData("public record R(int X);", "")]
    [InlineData("internal record struct R(int X);", "explicit|R")]
    [InlineData("record struct R(int X);", "implicit|R")]
    [InlineData("public record class R { private int _f; int _g; }", "explicit|_f implicit|_g")]
    [InlineData("public record struct R { private int _f; int _g; void M() { } }", "explicit|_f implicit|_g implicit|M")]
    [InlineData("public struct S { private int _f; int _g; void M() { } S(int x) { _f = x; _g = x; } }", "explicit|_f implicit|_g implicit|M implicit|S")]
    [InlineData("public struct S { private S(int x) { } }", "explicit|S")]
    [InlineData("public record R { private record N; record O; }", "explicit|N implicit|O")]
    public void Counts_RecordsRecordStructsAndStructs(string source, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, source));

    [Theory]
    [InlineData("delegate void D();", "implicit|D")]
    [InlineData("internal delegate void D();", "explicit|D")]
    [InlineData("public delegate void D();", "")]
    [InlineData("public class C { delegate void D(); }", "implicit|D")]
    [InlineData("public class C { private delegate void D(); }", "explicit|D")]
    [InlineData("public class C { public delegate void D(); }", "")]
    [InlineData("public class C { internal delegate void D(); }", "")]
    public void Counts_Delegates_TopLevelAndNested(string source, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, source));

    [Fact]
    public void YieldsNoSite_ForMembersOfAnExtensionBlock()
        => Assert.Equal("explicit|E", Probe.Joined(_counter, "internal static class E { extension(int x) { void M() { } int P => 0; } }"));

    [Fact]
    public void YieldsNoSite_ForTopLevelStatements()
        => Assert.Empty(Probe.Sites(_counter, "int x = 1;\nSystem.Console.WriteLine(x);"));

    [Fact]
    public void SiteSpan_IsTheIdentifier_AndForFieldsTheFirstVariable()
    {
        Assert.Equal("explicit|First implicit|Third", Probe.Joined(_counter, "public class C { private int First, Second; int Third = 1, Fourth; }"));
        Assert.Equal("explicit|E1", Probe.Joined(_counter, "public class C { private event System.Action E1, E2; }"));
        Assert.Equal("explicit|Name", Probe.Joined(_counter, "public class C { private string Name { get; } }"));
        Assert.Equal("explicit|C", Probe.Joined(_counter, "public class C { private C() { } }"));
    }

    [Fact]
    public void Counts_EachDeclaration_InSourceOrder()
    {
        Assert.Equal(
            "implicit|C explicit|_f implicit|M explicit|D implicit|X",
            Probe.Joined(_counter, "class C { private int _f; void M() { } private class D { int X; } }"));
    }

    [Fact]
    public void Describes_ItsFamily()
    {
        Assert.Equal("accessibility-modifiers", _counter.Family);
        Assert.Equal(["IDE0040", "RCS1018"], _counter.RuleIds);
        Assert.Equal(["explicit", "implicit"], _counter.Variants);
    }
}
