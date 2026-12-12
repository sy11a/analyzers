using Sy11a.Test.Mutation;

namespace Sy11a.Test.Tests;

public sealed class ProjectAssetsTests
{
    // Trimmed from the shape of src/Sy11a.Test/obj/project.assets.json: package entries with
    // compile/runtime/build groups, the NuGet `_._` and `bin/placeholder/` sentinels, `project`
    // entries, and a `packageFolders` list.
    // The version of the Meziantou.Analyzer entry in the fake layout below: no version the repository pins, so a bump of
    // the pin never touches the fixture.
    private const string NotThePinnedVersion = "3.0.291";

    private const string Assets = $$"""
        {
          "version": 3,
          "targets": {
            "net10.0/linux-x64": {
              "Ridden.Package/1.0.0": {
                "type": "package",
                "compile": { "lib/ridden/Ridden.dll": {} }
              }
            },
            "net10.0": {
              "Meziantou.Analyzer/{{NotThePinnedVersion}}": {
                "type": "package",
                "build": { "buildTransitive/Meziantou.Analyzer.props": {} }
              },
              "Microsoft.CodeAnalysis.Common/5.0.0": {
                "type": "package",
                "dependencies": { "System.Collections.Immutable": "9.0.0" },
                "compile": {
                  "lib/net9.0/Microsoft.CodeAnalysis.dll": { "related": ".xml" },
                  "lib/net9.0/Other.dll": {}
                },
                "runtime": { "lib/net9.0/Microsoft.CodeAnalysis.dll": {} }
              },
              "Sentinel.Package/2.0.0": {
                "type": "package",
                "compile": {
                  "lib/net10.0/_._": {},
                  "_._": {},
                  "bin/placeholder/Fake.dll": {},
                  "lib/net10.0/Real.dll": {}
                }
              },
              "Sy11a.Gate/1.0.0": {
                "type": "project",
                "framework": ".NETCoreApp,Version=v10.0",
                "compile": { "bin/placeholder/Sy11a.Gate.dll": {} }
              },
              "Unlisted.Package/1.0.0": {
                "type": "package",
                "compile": { "lib/net10.0/Unlisted.dll": {} }
              },
              "Typeless.Package/1.0.0": {
                "compile": { "lib/net10.0/Typeless.dll": {} }
              },
              "NoCompile.Package/1.0.0": {
                "type": "package"
              }
            },
            "net8.0": {
              "Old.Package/1.0.0": {
                "type": "package",
                "compile": { "lib/net8.0/Old.dll": {} }
              }
            }
          },
          "libraries": {
            "Ridden.Package/1.0.0": { "type": "package", "path": "ridden.package/1.0.0" },
            "Meziantou.Analyzer/{{NotThePinnedVersion}}": { "type": "package", "path": "meziantou.analyzer/{{NotThePinnedVersion}}" },
            "Microsoft.CodeAnalysis.Common/5.0.0": { "type": "package", "path": "microsoft.codeanalysis.common/5.0.0/" },
            "Sentinel.Package/2.0.0": { "type": "package", "path": "sentinel.package/2.0.0" },
            "Sy11a.Gate/1.0.0": { "type": "project", "path": "../Sy11a.Gate/Sy11a.Gate.csproj" },
            "Typeless.Package/1.0.0": { "type": "package", "path": "typeless.package/1.0.0" },
            "NoCompile.Package/1.0.0": { "type": "package", "path": "nocompile.package/1.0.0" },
            "Old.Package/1.0.0": { "type": "package", "path": "old.package/1.0.0" }
          },
          "packageFolders": {
            "/home/admin/.nuget/packages/": {},
            "/fallback/packages": {}
          }
        }
        """;

    private static string[] Paths(IReadOnlyList<CompileAsset> assets) =>
        [.. assets.Select(static a => a.RelativePath)];

    [Fact]
    public void Packages_and_their_compile_assets_are_listed_with_the_package_folders()
    {
        IReadOnlyList<CompileAsset> assets = ProjectAssets.Compile(Assets, "net10.0");

        Assert.Equal(
            [
                "microsoft.codeanalysis.common/5.0.0/lib/net9.0/Microsoft.CodeAnalysis.dll",
                "microsoft.codeanalysis.common/5.0.0/lib/net9.0/Other.dll",
                "sentinel.package/2.0.0/lib/net10.0/Real.dll",
            ],
            Paths(assets));
        Assert.All(assets, static a => Assert.Equal(["/home/admin/.nuget/packages/", "/fallback/packages/"], a.PackageFolders));
    }

    [Fact]
    public void Sentinels_project_libraries_and_unlisted_entries_are_skipped()
    {
        string[] paths = Paths(ProjectAssets.Compile(Assets, "net10.0"));

        Assert.DoesNotContain(paths, static p => p.EndsWith("_._", StringComparison.Ordinal));
        Assert.DoesNotContain(paths, static p => p.Contains("placeholder", StringComparison.Ordinal));
        Assert.DoesNotContain(paths, static p => p.Contains("Unlisted", StringComparison.Ordinal));
        Assert.DoesNotContain(paths, static p => p.Contains("Typeless", StringComparison.Ordinal));
        Assert.DoesNotContain(paths, static p => p.Contains("Gate", StringComparison.Ordinal));
    }

    [Fact]
    public void A_given_target_framework_picks_its_targets_entry()
    {
        Assert.Equal(["old.package/1.0.0/lib/net8.0/Old.dll"], Paths(ProjectAssets.Compile(Assets, "net8.0")));
        Assert.Equal(
            ["ridden.package/1.0.0/lib/ridden/Ridden.dll"],
            Paths(ProjectAssets.Compile(Assets, "net10.0/linux-x64")));
    }

    [Fact]
    public void An_unknown_target_framework_gives_nothing()
        => Assert.Empty(ProjectAssets.Compile(Assets, "net6.0"));

    [Fact]
    public void No_target_framework_picks_the_first_key_in_file_order_even_with_a_rid()
    {
        IReadOnlyList<CompileAsset> none = ProjectAssets.Compile(Assets, targetFramework: null);
        IReadOnlyList<CompileAsset> empty = ProjectAssets.Compile(Assets, string.Empty);

        Assert.Equal(["ridden.package/1.0.0/lib/ridden/Ridden.dll"], Paths(none));
        Assert.Equal(Paths(none), Paths(empty));
    }

    [Fact]
    public void No_target_framework_with_only_a_rid_key_uses_that_key()
    {
        const string ridOnly = """
            {
              "targets": { "net10.0/linux-x64": { "P/1.0.0": { "type": "package", "compile": { "lib/P.dll": {} } } } },
              "libraries": { "P/1.0.0": { "type": "package", "path": "p/1.0.0" } }
            }
            """;

        _ = Assert.Single(ProjectAssets.Compile(ridOnly, targetFramework: null));
        _ = Assert.Single(ProjectAssets.Compile(ridOnly, "net10.0/linux-x64"));
    }

    [Fact]
    public void Missing_package_folders_leave_the_folder_list_empty()
    {
        const string noFolders = """
            {
              "targets": { "net10.0": { "P/1.0.0": { "type": "package", "compile": { "lib/P.dll": {} } } } },
              "libraries": { "P/1.0.0": { "type": "package", "path": "p/1.0.0" } },
              "packageFolders": []
            }
            """;

        CompileAsset asset = Assert.Single(ProjectAssets.Compile(noFolders, "net10.0"));
        Assert.Empty(asset.PackageFolders);
        Assert.Equal("p/1.0.0/lib/P.dll", asset.RelativePath);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{ not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"libraries\":{}}")]
    [InlineData("{\"targets\":{\"net10.0\":{}}}")]
    [InlineData("{\"targets\":[],\"libraries\":{}}")]
    [InlineData("{\"targets\":{\"net10.0\":[]},\"libraries\":{}}")]
    [InlineData("{\"targets\":{},\"libraries\":{}}")]
    public void Unusable_json_gives_nothing(string? json)
    {
        Assert.Empty(ProjectAssets.Compile(json, "net10.0"));
        Assert.Empty(ProjectAssets.Compile(json, targetFramework: null));
    }
}
