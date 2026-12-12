using Sy11a.Test.Mutation;

namespace Sy11a.Test.Tests;

public sealed class NamespaceResolverTests
{
    private const string Root = "/repo";

    // Line 1 is outside every namespace, 3-6 is namespace A.B, 8-16 is namespace C with a nested D at 10-13.
    private const string Blocks = """
        class Outside { }

        namespace A.B
        {
            class InAb { }
        }

        namespace C
        {
            namespace D
            {
                class InCd { }
            }

            class InC { }
        }
        """;

    private const string FileScoped = """
        class Before { }
        namespace F.G;

        class After { }
        """;

    private static NamespaceResolver Resolver(string relative, string text) =>
        NamespaceResolver.Build([($"{Root}/{relative}", text)], Root, TestContext.Current.CancellationToken);

    [Fact]
    public void A_block_namespace_encloses_its_lines()
        => Assert.Equal("A.B", Resolver("src/X.cs", Blocks).NamespaceAt("src/X.cs", 5));

    [Fact]
    public void Nested_block_namespaces_are_joined_with_a_dot()
        => Assert.Equal("C.D", Resolver("src/X.cs", Blocks).NamespaceAt("src/X.cs", 11));

    [Fact]
    public void A_line_after_the_nested_block_belongs_to_the_outer_namespace()
        => Assert.Equal("C", Resolver("src/X.cs", Blocks).NamespaceAt("src/X.cs", 14));

    [Fact]
    public void A_file_scoped_namespace_encloses_the_lines_after_it()
        => Assert.Equal("F.G", Resolver("src/X.cs", FileScoped).NamespaceAt("src/X.cs", 4));

    [Fact]
    public void A_line_outside_every_namespace_in_an_indexed_file_is_the_global_namespace()
        => Assert.Equal(string.Empty, Resolver("src/X.cs", Blocks).NamespaceAt("src/X.cs", 1));

    [Fact]
    public void An_unindexed_file_gives_null()
        => Assert.Null(Resolver("src/X.cs", Blocks).NamespaceAt("src/Other.cs", 5));

    [Fact]
    public void Backslash_paths_are_normalised()
        => Assert.Equal("A.B", Resolver("src/X.cs", Blocks).NamespaceAt(@"src\X.cs", 5));

    [Fact]
    public void A_source_outside_the_repository_is_not_indexed()
    {
        NamespaceResolver resolver = NamespaceResolver.Build([("/elsewhere/X.cs", Blocks)], Root, TestContext.Current.CancellationToken);

        Assert.Null(resolver.NamespaceAt("/elsewhere/X.cs", 5));
    }

    [Fact]
    public void A_null_path_throws()
        => _ = Assert.Throws<ArgumentNullException>(() => Resolver("src/X.cs", Blocks).NamespaceAt(null!, 1));
}
