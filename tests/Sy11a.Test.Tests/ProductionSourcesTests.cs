using System.Runtime.Versioning;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class ProductionSourcesTests
{
    [Fact]
    public void Bin_obj_and_nested_project_directories_are_skipped_and_output_is_sorted()
    {
        using TempDirectory temp = new();
        _ = temp.WriteFile("src/Prod/Prod.csproj", "<Project />");
        _ = temp.WriteFile("src/Prod/B.cs", "class B;");
        _ = temp.WriteFile("src/Prod/A.cs", "class A;");
        _ = temp.WriteFile("src/Prod/Sub/C.cs", "class C;");
        _ = temp.WriteFile("src/Prod/bin/Debug/Gen.cs", "class Gen;");
        _ = temp.WriteFile("src/Prod/obj/Obj.cs", "class Obj;");
        _ = temp.WriteFile("src/Prod/Sub/obj/Deep.cs", "class Deep;");
        _ = temp.WriteFile("src/Prod/Nested/Nested.csproj", "<Project />");
        _ = temp.WriteFile("src/Prod/Nested/N.cs", "class N;");
        _ = temp.WriteFile("src/Prod/Nested/Inner/I.cs", "class I;");
        _ = temp.WriteFile("src/Prod/Sub/readme.txt", "not source");

        IReadOnlyList<(string AbsolutePath, string Text)> sources = ProductionSources.Read("src/Prod", temp.Path);

        Assert.Equal(
            [
                (temp.Combine("src", "Prod", "A.cs"), "class A;"),
                (temp.Combine("src", "Prod", "B.cs"), "class B;"),
                (temp.Combine("src", "Prod", "Sub", "C.cs"), "class C;"),
            ],
            sources);
    }

    [Fact]
    public void Missing_directory_gives_no_sources()
    {
        using TempDirectory temp = new();

        Assert.Empty(ProductionSources.Read("src/Missing", temp.Path));
    }

    [Fact]
    public void Repository_root_project_reads_the_whole_tree()
    {
        using TempDirectory temp = new();
        _ = temp.WriteFile("Root.csproj", "<Project />");
        _ = temp.WriteFile("R.cs", "class R;");
        _ = temp.WriteFile("lib/L.cs", "class L;");

        IReadOnlyList<(string AbsolutePath, string Text)> sources = ProductionSources.Read(string.Empty, temp.Path);

        Assert.Equal(2, sources.Count);
    }

    [Fact]
    public void Null_arguments_throw()
    {
        _ = Assert.Throws<ArgumentNullException>(() => ProductionSources.Read("x", repositoryRoot: null!));
        _ = Assert.Throws<ArgumentNullException>(() => ProductionSources.Read(productionProjectDirectory: null!, "x"));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void Unreadable_source_file_is_a_source_read_exception()
    {
        using TempDirectory temp = new();
        string file = temp.WriteFile("src/Prod/Locked.cs", "class Locked;");
        File.SetUnixFileMode(file, UnixFileMode.None);
        try
        {
            if (CanRead(file))
            {
                Assert.Skip("running with privileges that ignore file modes");
            }

            SourceReadException ex = Assert.Throws<SourceReadException>(() => ProductionSources.Read("src/Prod", temp.Path));
            Assert.Contains("could not read", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void Unreadable_subdirectory_is_a_source_read_exception()
    {
        using TempDirectory temp = new();
        _ = temp.WriteFile("src/Prod/Locked/L.cs", "class L;");
        string directory = temp.Combine("src", "Prod", "Locked");
        File.SetUnixFileMode(directory, UnixFileMode.None);
        try
        {
            if (CanList(directory))
            {
                Assert.Skip("running with privileges that ignore file modes");
            }

            _ = Assert.Throws<SourceReadException>(() => ProductionSources.Read("src/Prod", temp.Path));
        }
        finally
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static bool CanRead(string file)
    {
        try
        {
            _ = File.ReadAllText(file);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool CanList(string directory)
    {
        try
        {
            _ = Directory.GetFileSystemEntries(directory);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
