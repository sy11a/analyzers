using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The "first and N more" text that SYG0104 and SYG0111 use to name paths in a message.
/// </summary>
public sealed class PathListTests
{
    [Fact]
    public void Describe_names_one_path_alone()
        => Assert.Equal("a.cs", PathList.Describe(["a.cs"]));

    [Fact]
    public void Describe_names_three_paths_as_first_and_two_more()
        => Assert.Equal("a.cs and 2 more", PathList.Describe(["a.cs", "b.cs", "c.cs"]));

    [Fact]
    public void Describe_names_two_paths_as_first_and_one_more()
        => Assert.Equal("a.cs and 1 more", PathList.Describe(["a.cs", "b.cs"]));

    [Fact]
    public void Describe_of_no_path_is_empty()
        => Assert.Equal(string.Empty, PathList.Describe([]));

    [Fact]
    public void Describe_refuses_null()
        => _ = Assert.Throws<ArgumentNullException>(static () => PathList.Describe(null!));
}
