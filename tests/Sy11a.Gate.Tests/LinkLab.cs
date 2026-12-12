using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The three temporary directories of a link test: the tree under test (<c>{R}</c>), a place outside it (<c>{O}</c>) and a holder for aliases (<c>{H}</c>);
/// removed on dispose. A scenario is written as text: <c>make P</c> (a file), <c>mkdir P</c>, <c>dir-link P -> T</c> and <c>file-link P -> T</c>,
/// separated by <c>;</c>, where a path may start with one of the three names and <c>/</c> separates segments.
/// </summary>
internal sealed class LinkLab : IDisposable
{
    private readonly TempDirectory? _ownedRoot;

    private LinkLab(string? root)
    {
        _ownedRoot = root is null ? new TempDirectory() : null;
        RootPath = root ?? _ownedRoot!.Path;
    }

    private string RootPath { get; }

    private TempDirectory Outside { get; } = new();

    private TempDirectory Holder { get; } = new();

    /// <summary>
    /// A lab in which the scenario has been built.
    /// </summary>
    public static LinkLab With(string scenario) => Over(root: null, scenario);

    /// <summary>
    /// A lab in which the scenario has been built over a tree that already exists (the root is not removed on dispose).
    /// </summary>
    public static LinkLab Over(string? root, string scenario)
    {
        LinkLab lab = new(root);
        try
        {
            lab.Build(scenario);
        }
        catch (Exception)
        {
            lab.Dispose();
            throw;
        }

        return lab;
    }

    /// <summary>
    /// The text with the three directory names replaced by their paths and the segment separators made native.
    /// </summary>
    public string Resolve(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Replace("{R}", RootPath, StringComparison.Ordinal).Replace("{O}", Outside.Path, StringComparison.Ordinal).Replace("{H}", Holder.Path, StringComparison.Ordinal).Replace('/', Path.DirectorySeparatorChar);
    }

    /// <summary>
    /// The expected value of a table cell: null stays null, any other text is resolved.
    /// </summary>
    public string? Expect(string? text) => text is null ? null : Resolve(text);

    /// <summary>
    /// Builds the scenario and checks that <see cref="TreeLinkWalk.FirstLink"/> of the tracked path under the root gives the expected path (null for a null cell).
    /// </summary>
    public static void CheckFirstLink(string scenario, string root, string trackedPath, string? expected)
    {
        using LinkLab lab = With(scenario);
        Assert.Equal(lab.Expect(expected), TreeLinkWalk.FirstLink(lab.Resolve(root), trackedPath));
    }

    /// <summary>
    /// Builds the scenario and checks the first obstruction of the output path under the root: its real path and the caller's spelling (both null for a clear way).
    /// </summary>
    public static void CheckObstruction(string scenario, string path, string root, string? expectedPath, string? expectedSpelled)
    {
        using LinkLab lab = With(scenario);
        TreeObstruction? found = TreeLinkWalk.FirstObstruction(lab.Resolve(path), lab.Resolve(root));
        Assert.Equal(lab.Expect(expectedPath), found?.Path);
        Assert.Equal(lab.Expect(expectedSpelled), found?.Spelled);
        Assert.False(found?.Unreadable ?? false);
    }

    /// <summary>
    /// <see cref="TreeLinkWalk.FirstObstruction"/> of the path under the root is an unreadable obstruction (a link loop).
    /// </summary>
    public void AssertUnreadableObstruction(string path, string root)
    {
        TreeObstruction? found = TreeLinkWalk.FirstObstruction(Resolve(path), Resolve(root));
        _ = Assert.NotNull(found);
        Assert.True(found.Value.Unreadable);
    }

    /// <summary>
    /// The way to the output path under the root holds no link of the tree (<see cref="TreeLinkWalk.FirstObstruction"/> finds none).
    /// </summary>
    public static void AssertClearWay(LinkLab lab, string path, string root)
        => Assert.Null(TreeLinkWalk.FirstObstruction(Path.GetFullPath(lab.Resolve(path)), lab.Resolve(root)));

    /// <summary>
    /// Nothing was written into, or through a link to, the outside place.
    /// </summary>
    public void AssertOutsideUntouched() => Assert.Empty(Directory.EnumerateFileSystemEntries(Outside.Path));

    public void Dispose()
    {
        _ownedRoot?.Dispose();
        Outside.Dispose();
        Holder.Dispose();
    }

    private void Build(string scenario)
    {
        foreach (string step in scenario.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] verbAndRest = step.Split(' ', 2);
            if (verbAndRest.Length is not 2)
            {
                throw new FormatException("the step '" + step + "' names no path");
            }

            string[] pathAndTarget = verbAndRest[1].Split(" -> ", StringSplitOptions.TrimEntries);
            string path = Resolve(pathAndTarget[0]);
            bool isLink = verbAndRest[0] is "dir-link" or "file-link";
            if (isLink && pathAndTarget.Length is not 2)
            {
                throw new FormatException("the step '" + step + "' names no link target (expected '" + verbAndRest[0] + " P -> T')");
            }

            switch (verbAndRest[0])
            {
                case "make":
                    {
                        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        File.WriteAllText(path, "x");
                        break;
                    }

                case "mkdir":
                    {
                        _ = Directory.CreateDirectory(path);
                        break;
                    }

                case "dir-link":
                    {
                        TestLinks.Dir(path, Resolve(pathAndTarget[1]));
                        break;
                    }

                case "file-link":
                    {
                        TestLinks.FileLink(path, Resolve(pathAndTarget[1]));
                        break;
                    }

                default:
                    {
                        throw new FormatException("unknown step " + step);
                    }
            }
        }
    }
}
