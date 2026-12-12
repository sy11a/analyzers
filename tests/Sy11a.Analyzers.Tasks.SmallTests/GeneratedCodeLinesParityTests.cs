using Microsoft.Build.Framework;

namespace Sy11a.Analyzers.Tasks.SmallTests;

/// <summary>
/// #1368 C1: the precompiled Sy11aComputeGeneratedCodeLines the package ships and the inline copy this repository's own build
/// keeps (Directory.Build.targets) write byte-equal generated_code editorconfigs on the same inputs. The lint recomputes the
/// content and refuses a file that differs (RepositoryChecks.GeneratedCodeConfigContentMatches), so a drift between the two
/// would pass in-tree and fail every consumer, or the reverse.
/// </summary>
public sealed class GeneratedCodeLinesParityTests : IDisposable
{
    private const string Obj = "obj/";
    private const string Bin = "bin/";
    private const string OutputFile = "obj/Debug/App.Sy11aGeneratedCode.globalconfig";

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-tasks-parity-").FullName;

    private string ProjectDirectory => Path.Combine(_root, "App");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static readonly Dictionary<string, string[]> _itemSets = new(StringComparer.Ordinal)
    {
        ["plain"] = ["Program.cs", "Sub/Widget.cs"],
        ["glob metacharacters"] = ["a*b.cs", "q?.cs", "[x].cs", "{y}.cs", "c,d.cs", "hash#.cs", "all*?[]{},#.cs"],
        ["literal backslash"] = ["back\\slash.cs", "two\\\\back.cs"],
        ["linked file outside the project"] = ["../Shared/Linked.cs", "../../Far/Away.cs"],
        ["obj and bin items"] = ["obj/Debug/App.AssemblyInfo.cs", "bin/Debug/Copied.cs", "Bin/SourceNotOutput.cs", "objective/Source.cs"],
        ["ef migration names"] =
            [
                "Migrations/20240101120000_InitialCreate.cs",
                "Migrations/20240101120000_InitialCreate.Designer.cs",
                "Migrations/20240101120000_Add-Table.cs",
                "Migrations/20240101120000_Add-Table.Designer.cs",
                "Migrations/AppDbContextModelSnapshot.cs",
                "Migrations/2024010112000_TooShort.cs",
                "Migrations/App-DbModelSnapshot.cs",
            ],
        ["empty item list"] = [],
    };

    public static TheoryData<string> ItemSets { get; } = [.. _itemSets.Keys];

    [Theory]
    [MemberData(nameof(ItemSets))]
    public void BothTasks_WriteByteEqualFiles(string name)
    {
        string[] specs = _itemSets[name];
        byte[] inline = RunInline(Items(specs), "inline");
        byte[] precompiled = RunPrecompiled(Items(specs), "precompiled");

        Assert.True(inline.AsSpan().SequenceEqual(precompiled), $"{name}: the inline and the precompiled task wrote different bytes");
    }

    [Fact]
    public void BothTasks_SkipAnItemThatComesFromAPackage_AndWriteTheSameBytes()
    {
        static ITaskItem[] PackageItems()
        {
            return
            [
                new FakeTaskItem("Program.cs"),
                new FakeTaskItem("/packages/some.package/1.0.0/contentFiles/cs/any/Shim.cs", new Dictionary<string, string>(StringComparer.Ordinal) { ["NuGetPackageId"] = "Some.Package" }),
            ];
        }

        byte[] inline = RunInline(PackageItems(), "inline");
        byte[] precompiled = RunPrecompiled(PackageItems(), "precompiled");

        Assert.Equal(inline, precompiled);
        Assert.DoesNotContain("Shim.cs", System.Text.Encoding.UTF8.GetString(precompiled), StringComparison.Ordinal);
    }

    [Fact]
    public void BothTasks_SkipANullItem_AndWriteTheSameBytes()
    {
        byte[] inline = RunInline([new FakeTaskItem("Program.cs"), null!], "inline");
        byte[] precompiled = RunPrecompiled([new FakeTaskItem("Program.cs"), null!], "precompiled");

        Assert.Equal(inline, precompiled);
    }

    // The bytes themselves, so the two cannot agree on a wrong file: the header, the escaped sections in item order, the EF
    // migration marked true, '\n' line ends, no BOM, and the obj/bin/package items left out.
    [Fact]
    public void ThePrecompiledTask_WritesTheExpectedContent()
    {
        string project = ProjectDirectory + "/";
        ITaskItem[] items =
        [
            new FakeTaskItem("a*b?[c]{d},e#f\\g.cs"),
            new FakeTaskItem("Migrations/20240101120000_Init.cs"),
            new FakeTaskItem("../Shared/Linked.cs"),
            new FakeTaskItem("obj/Debug/Gen.cs"),
            new FakeTaskItem("bin/Debug/Out.cs"),
        ];

        byte[] written = RunPrecompiled(items, "precompiled");

        string expected = "is_global = true\n"
            + $"[{project}a\\*b\\?\\[c\\]\\{{d\\}}\\,e\\#f\\\\g.cs]\ngenerated_code = false\n"
            + $"[{project}Migrations/20240101120000_Init.cs]\ngenerated_code = true\n"
            + $"[{_root}/Shared/Linked.cs]\ngenerated_code = false\n";
        Assert.Equal(expected, System.Text.Encoding.UTF8.GetString(written));
        Assert.False(written.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]), "the file starts with a BOM");
    }

    // The old WriteOnlyWhenDifferent: an unchanged content leaves the file (and its time stamp) alone, so the build stays
    // incremental; a changed content is written. Each task leaves the other's file alone too, which only holds when both
    // write the same bytes.
    [Fact]
    public void BothTasks_RewriteTheFileOnlyWhenItsContentDiffers()
    {
        DateTime stamp = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        string path = Path.Combine(ProjectDirectory, OutputFile);
        _ = RunInline(Items(["Program.cs"]), "shared");
        File.SetLastWriteTimeUtc(path, stamp);

        _ = RunPrecompiled(Items(["Program.cs"]), "shared");
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
        _ = RunInline(Items(["Program.cs"]), "shared");
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));

        _ = RunPrecompiled(Items(["Program.cs", "Other.cs"]), "shared");
        Assert.NotEqual(stamp, File.GetLastWriteTimeUtc(path));
        Assert.Contains("Other.cs]", File.ReadAllText(path), StringComparison.Ordinal);

        File.SetLastWriteTimeUtc(path, stamp);
        _ = RunInline(Items(["Program.cs"]), "shared");
        Assert.NotEqual(stamp, File.GetLastWriteTimeUtc(path));
        Assert.DoesNotContain("Other.cs]", File.ReadAllText(path), StringComparison.Ordinal);
    }

    private static ITaskItem[] Items(string[] specs) => [.. specs.Select(spec => new FakeTaskItem(spec))];

    // Each implementation writes below its own project copy (the same relative layout), so the section paths match only
    // when the project directories do: both run on the one ProjectDirectory and the file is moved aside after the run.
    private byte[] RunInline(ITaskItem[] items, string label)
    {
        Assert.True(InlineGeneratedCodeTask.Execute(items, ProjectDirectory, Obj, Bin, OutputFile));
        return Collect(label);
    }

    private byte[] RunPrecompiled(ITaskItem[] items, string label)
    {
        GeneratedCodeLinesTaskFactory factory = new();
        ITask task = factory.CreateTask(taskFactoryLoggingHost: null!);
        IGeneratedTask generated = Assert.IsType<IGeneratedTask>(task, exactMatch: false);
        Dictionary<string, object> values = new(StringComparer.Ordinal)
        {
            ["CompileItems"] = items,
            ["ProjectDirectory"] = ProjectDirectory,
            ["BaseIntermediateOutputPath"] = Obj,
            ["BaseOutputPath"] = Bin,
            ["File"] = OutputFile,
        };
        foreach (TaskPropertyInfo parameter in factory.GetTaskParameters())
        {
            generated.SetPropertyValue(parameter, values[parameter.Name]);
        }

        Assert.True(task.Execute());
        factory.CleanupTask(task);
        return Collect(label);
    }

    // The written bytes; the file stays in place for the "shared" label (the rewrite row), else it is moved aside so the
    // next run starts without one.
    private byte[] Collect(string label)
    {
        string path = Path.Combine(ProjectDirectory, OutputFile);
        byte[] bytes = File.ReadAllBytes(path);
        if (!string.Equals(label, "shared", StringComparison.Ordinal))
        {
            File.Move(path, Path.Combine(_root, label + "-" + Guid.NewGuid().ToString("N") + ".globalconfig"));
        }

        return bytes;
    }
}
