using System.Globalization;
using Sy11a.Deps.Inputs;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The head's tree listing as the paths the gate looks for (0011 R-062, plan ruling "Target frameworks without a build"): the
/// projects and solutions with case-insensitive extensions, the nearest <c>Directory.Build.props</c>, the targets and rsp
/// files of the project's directories, the build files of another case (review 1.4-r13) and the tracked files of an obj
/// directory in another case (review 1.4, item 3). Built from entries in memory.
/// </summary>
public sealed class HeadTreeTests
{
    private const string Oid = "0123456789abcdef0123456789abcdef01234567";

    private static GitTreeEntry Blob(string path) => new("100644", GitTreeEntryType.Blob, Oid, 10, path);

    private static HeadTree Of(params string[] paths) => new([.. paths.Select(static p => Blob(p))]);

    // ---- entries

    [Fact]
    public void An_entry_is_found_by_its_exact_path_only()
    {
        HeadTree tree = Of("src/a.csproj");

        Assert.Equal("src/a.csproj", tree.Entry("src/a.csproj")?.Path);
        Assert.Null(tree.Entry("SRC/a.csproj"));
        Assert.Null(tree.Entry("src/b.csproj"));
    }

    [Fact]
    public void Only_a_blob_entry_counts_as_a_blob()
    {
        HeadTree tree = new(
        [
            Blob("a.csproj"),
            new GitTreeEntry("040000", GitTreeEntryType.Tree, Oid, Size: null, "dir"),
            new GitTreeEntry("160000", GitTreeEntryType.Commit, Oid, Size: null, "sub"),
        ]);

        Assert.True(tree.HasBlob("a.csproj"));
        Assert.False(tree.HasBlob("dir"));
        Assert.False(tree.HasBlob("sub"));
        Assert.False(tree.HasBlob("missing"));
    }

    [Fact]
    public void A_path_listed_twice_keeps_the_last_entry()
    {
        HeadTree tree = new([new GitTreeEntry("100644", GitTreeEntryType.Blob, Oid, 1, "a"), new GitTreeEntry("100755", GitTreeEntryType.Blob, Oid, 2, "a")]);

        Assert.Equal("100755", tree.Entry("a")?.Mode);
    }

    // ---- projects and solutions

    [Fact]
    public void Projects_are_every_project_file_in_path_order_with_the_extension_matched_ignoring_case()
    {
        HeadTree tree = Of("z/z.fsproj", "b/b.CSPROJ", "a/a.csproj", "c.VbProj", "a/a.csproj.bak", "x.proj", "d.slnx");

        Assert.Equal(["a/a.csproj", "b/b.CSPROJ", "c.VbProj", "z/z.fsproj"], tree.Projects());
    }

    [Fact]
    public void Solutions_are_sln_and_slnx_files_only_and_a_slnf_is_not_one()
    {
        HeadTree tree = Of("b/app.SLNX", "app.sln", "filter.slnf", "A.SLN", "app.sln.bak");

        Assert.Equal(["A.SLN", "app.sln", "b/app.SLNX"], tree.Solutions());
    }

    // ---- the nearest props

    [Fact]
    public void The_nearest_props_is_the_first_walking_up_from_the_projects_directory()
    {
        HeadTree tree = Of("Directory.Build.props", "src/Directory.Build.props", "src/a/a.csproj", "src/a/b/b.csproj", "lib/l.csproj");

        Assert.Equal("src/Directory.Build.props", tree.NearestProps("src/a/a.csproj"));
        Assert.Equal("src/Directory.Build.props", tree.NearestProps("src/a/b/b.csproj"));
        Assert.Equal("Directory.Build.props", tree.NearestProps("lib/l.csproj"));
        Assert.Equal("Directory.Build.props", tree.NearestProps("root.csproj"));
    }

    [Fact]
    public void A_props_in_the_projects_own_directory_is_the_nearest()
    {
        HeadTree tree = Of("src/Directory.Build.props", "src/a/Directory.Build.props", "src/a/a.csproj");

        Assert.Equal("src/a/Directory.Build.props", tree.NearestProps("src/a/a.csproj"));
    }

    [Fact]
    public void No_props_on_the_way_up_is_null_and_a_props_below_or_beside_is_not_on_the_way()
    {
        HeadTree tree = Of("src/a/Directory.Build.props", "other/Directory.Build.props", "src/a/a.csproj", "src/b.csproj");

        Assert.Null(tree.NearestProps("src/b.csproj"));
        Assert.Null(tree.NearestProps("c.csproj"));
    }

    [Fact]
    public void A_props_in_another_case_is_not_found_by_the_exact_lookup()
    {
        HeadTree tree = Of("directory.build.props", "src/a.csproj");

        Assert.Null(tree.NearestProps("src/a.csproj"));
    }

    [Fact]
    public void A_gitlink_under_the_props_name_is_still_a_found_path_and_the_reads_word_decides()
    {
        HeadTree tree = new(
        [
            new GitTreeEntry("160000", GitTreeEntryType.Commit, Oid, Size: null, "Directory.Build.props"),
            Blob("a.csproj"),
        ]);

        Assert.Equal("Directory.Build.props", tree.NearestProps("a.csproj"));
    }

    // ---- the next ancestor above a file (issue #966)

    [Fact]
    public void The_next_ancestor_is_the_nearest_one_above_the_files_own_directory()
    {
        HeadTree tree = Of("Directory.Build.props", "src/Directory.Build.props", "src/a/Directory.Build.props", "src/a/a.csproj");

        Assert.Equal("src/Directory.Build.props", tree.NextAncestorOf("Directory.Build.props", "src/a/a.csproj"));
        Assert.Equal("Directory.Build.props", tree.NextAncestorOf("Directory.Build.props", "src/Directory.Build.props"));
    }

    [Fact]
    public void The_files_own_directory_is_skipped_by_the_next_ancestor()
    {
        HeadTree tree = Of("src/Directory.Build.props", "src/a/Directory.Build.props");

        Assert.Equal("src/Directory.Build.props", tree.NextAncestorOf("Directory.Build.props", "src/a/Directory.Build.props"));
    }

    [Fact]
    public void The_next_ancestor_is_found_by_its_exact_name_only()
    {
        HeadTree tree = Of("src/directory.build.props", "src/a/a.csproj");

        Assert.Null(tree.NextAncestorOf("Directory.Build.props", "src/a/a.csproj"));
    }

    [Fact]
    public void No_ancestor_carries_the_name_is_no_next_ancestor()
    {
        HeadTree tree = Of("src/a/a.csproj", "src/a/Directory.Build.targets");

        Assert.Null(tree.NextAncestorOf("Directory.Build.props", "src/a/a.csproj"));
    }

    [Fact]
    public void The_root_is_the_last_ancestor_the_next_ancestor_walks_to()
    {
        HeadTree tree = Of("Directory.Build.props");

        Assert.Equal("Directory.Build.props", tree.NextAncestorOf("Directory.Build.props", "src/a/a.csproj"));
    }

    // ---- targets and rsp

    // Review r45, m1: MSBuild imports only the NEAREST ancestor's
    // `Directory.Build.targets` — the farther ancestors' targets text is
    // no part of the evaluation — while every ancestor's rsp may pass
    // `-p:TargetFramework`, so the list keeps each one, nearest first.
    [Fact]
    public void The_evaluated_files_are_each_ancestors_rsp_nearest_first_and_the_nearest_targets_alone()
    {
        HeadTree tree = Of(
            "Directory.Build.rsp",
            "Directory.Build.targets",
            "src/Directory.Build.targets",
            "src/a/Directory.Build.rsp",
            "src/a/Directory.Build.targets",
            "src/a/a.csproj",
            "src/other/Directory.Build.targets");

        Assert.Equal(
            [
                "src/a/Directory.Build.rsp",
                "Directory.Build.rsp",
                "src/a/Directory.Build.targets",
            ],
            tree.EvaluatedFiles("src/a/a.csproj"));
    }

    [Fact]
    public void No_targets_or_rsp_above_is_an_empty_list()
    {
        HeadTree tree = Of("src/other/Directory.Build.targets", "src/a/a.csproj");

        Assert.Empty(tree.EvaluatedFiles("src/a/a.csproj"));
    }

    // ---- build files in another case

    [Fact]
    public void A_build_file_whose_name_differs_in_case_is_reported_with_the_exact_name_to_rename_it_to()
    {
        HeadTree tree = Of("directory.build.props", "src/Directory.build.TARGETS", "src/a/Directory.Build.RSP", "src/a/a.csproj");

        Assert.Equal(
            [
                ("src/a/Directory.Build.RSP", "Directory.Build.rsp"),
                ("src/Directory.build.TARGETS", "Directory.Build.targets"),
                ("directory.build.props", "Directory.Build.props"),
            ],
            tree.BuildFilesInAnotherCase("src/a/a.csproj"));
    }

    [Fact]
    public void A_build_file_under_a_directory_that_differs_in_case_is_reported_with_the_path_to_rename_it_to()
    {
        HeadTree tree = Of("SRC/Directory.Build.props", "src/a/a.csproj");

        Assert.Equal(
            [("SRC/Directory.Build.props", "src/Directory.Build.props")],
            tree.BuildFilesInAnotherCase("src/a/a.csproj"));
    }

    [Fact]
    public void A_directory_in_another_case_and_a_name_in_another_case_rename_to_the_exact_path_and_name()
    {
        HeadTree tree = Of("SRC/A/directory.build.props", "src/a/a.csproj");

        Assert.Equal(
            [("SRC/A/directory.build.props", "src/a/Directory.Build.props")],
            tree.BuildFilesInAnotherCase("src/a/a.csproj"));
    }

    [Fact]
    public void The_exact_spelling_is_the_file_the_gate_reads_and_is_not_reported()
    {
        HeadTree tree = Of("Directory.Build.props", "src/Directory.Build.targets", "src/a/Directory.Build.rsp", "src/a/a.csproj");

        Assert.Empty(tree.BuildFilesInAnotherCase("src/a/a.csproj"));
    }

    [Fact]
    public void A_build_file_beside_or_below_the_project_is_not_reported_for_it()
    {
        HeadTree tree = Of("other/directory.build.props", "src/a/b/directory.build.props", "src/a/a.csproj");

        Assert.Empty(tree.BuildFilesInAnotherCase("src/a/a.csproj"));
    }

    [Fact]
    public void A_project_in_the_root_is_judged_against_the_root_files_only()
    {
        HeadTree tree = Of("directory.build.props", "src/directory.build.props", "a.csproj");

        Assert.Equal([("directory.build.props", "Directory.Build.props")], tree.BuildFilesInAnotherCase("a.csproj"));
    }

    [Fact]
    public void Several_build_files_of_one_directory_come_in_path_order()
    {
        HeadTree tree = Of("directory.build.targets", "directory.build.props", "a.csproj");

        Assert.Equal(
            [("directory.build.props", "Directory.Build.props"), ("directory.build.targets", "Directory.Build.targets")],
            tree.BuildFilesInAnotherCase("a.csproj"));
    }

    [Fact]
    public void A_file_named_like_a_build_file_in_more_than_case_is_not_one()
    {
        HeadTree tree = Of("Directory.Build.props.bak", "Directory.Build.prop", "a.csproj");

        Assert.Empty(tree.BuildFilesInAnotherCase("a.csproj"));
    }

    // ---- the files MSBuild imports around the project (d09o)

    [Fact]
    public void The_evaluated_files_add_the_nearest_packages_props_the_projects_obj_extensions_and_its_user_file()
    {
        HeadTree tree = Of(
            "Directory.Packages.props",
            "src/Directory.Packages.props",
            "src/Directory.Build.targets",
            "src/a/a.csproj",
            "src/a/a.csproj.user",
            "src/a/a.csproj.USER",
            "src/a/a.csproj.user.bak",
            "src/a/a.csproj.users",
            "src/a/b.csproj.user",
            "src/a/obj/a.csproj.nuget.g.props",
            "src/a/obj/a.csproj.nuget.g.targets",
            "src/a/obj/a.csproj.props",
            "src/a/obj/a.csproj.nuget.cache",
            "src/a/obj/b.csproj.nuget.g.props");

        string[] expected =
        [
            "src/Directory.Build.targets",
            "src/Directory.Packages.props",
            "src/a/obj/a.csproj.nuget.g.props",
            "src/a/obj/a.csproj.nuget.g.targets",
            "src/a/obj/a.csproj.props",
            "src/a/a.csproj.USER",
            "src/a/a.csproj.user",
        ];
        Assert.Equal(expected.Order(StringComparer.Ordinal), tree.EvaluatedFiles("src/a/a.csproj").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_user_file_and_the_obj_files_are_found_among_thousands_of_siblings()
    {
        List<string> paths = ["src/a.csproj", "src/a.csproj.user", "src/a.csproj.users", "src/a.csprojx.user", "src/obj/a.csproj.g.props"];
        for (int i = 0; i < 3000; i++)
        {
            paths.Add(string.Create(CultureInfo.InvariantCulture, $"src/f{i:D5}.txt"));
            paths.Add(string.Create(CultureInfo.InvariantCulture, $"src/obj/f{i:D5}.props"));
        }

        HeadTree tree = Of([.. paths]);

        string[] files = [.. tree.EvaluatedFiles("src/a.csproj").Order(StringComparer.Ordinal)];
        Assert.Equal(["src/a.csproj.user", "src/obj/a.csproj.g.props"], files);
    }

    [Fact]
    public void A_project_with_no_extension_files_gets_none()
        => Assert.Empty(Of("src/a.csproj", "src/obj/other.props").EvaluatedFiles("src/a.csproj"));

    // ---- the obj directory in another case (d09o, review 1.4 item 3)

    [Fact]
    public void A_file_under_an_obj_directory_in_another_case_is_reported_with_the_exact_path_to_rename_it_to()
    {
        HeadTree tree = Of("src/a/OBJ/a.csproj.nuget.g.props", "src/a/a.csproj");

        Assert.Equal(
            [("src/a/OBJ/a.csproj.nuget.g.props", "src/a/obj/a.csproj.nuget.g.props")],
            tree.ObjFilesInAnotherCase("src/a/a.csproj"));
    }

    [Fact]
    public void Every_file_of_the_directory_is_reported_whatever_its_name_in_path_order_ignoring_case()
    {
        HeadTree tree = Of("src/a/OBJ/b.props", "src/a/Obj/a.txt", "src/a/a.csproj");

        Assert.Equal(
            [("src/a/Obj/a.txt", "src/a/obj/a.txt"), ("src/a/OBJ/b.props", "src/a/obj/b.props")],
            tree.ObjFilesInAnotherCase("src/a/a.csproj"));
    }

    [Fact]
    public void An_obj_under_a_parent_directory_in_another_case_is_reported_too()
    {
        HeadTree tree = Of("SRC/a/obj/x.props", "src/a/a.csproj");

        Assert.Equal([("SRC/a/obj/x.props", "src/a/obj/x.props")], tree.ObjFilesInAnotherCase("src/a/a.csproj"));
    }

    [Fact]
    public void The_exact_obj_directory_is_read_as_ever_and_is_not_reported()
    {
        HeadTree tree = Of("src/a/obj/a.csproj.nuget.g.props", "src/a/a.csproj");

        Assert.Empty(tree.ObjFilesInAnotherCase("src/a/a.csproj"));
    }

    [Fact]
    public void The_exact_spelling_beside_one_in_another_case_reports_only_the_other_case()
    {
        HeadTree tree = Of("src/a/obj/a.props", "src/a/OBJ/b.props", "src/a/a.csproj");

        Assert.Equal([("src/a/OBJ/b.props", "src/a/obj/b.props")], tree.ObjFilesInAnotherCase("src/a/a.csproj"));
    }

    [Fact]
    public void An_obj_in_another_case_that_belongs_to_another_directory_or_lies_deeper_is_not_reported_for_the_project()
    {
        HeadTree tree = Of("src/b/OBJ/b.props", "src/a/OBJ/sub/x.props", "src/a/b/OBJ/y.props", "OBJ/z.props", "src/a/a.csproj");

        Assert.Empty(tree.ObjFilesInAnotherCase("src/a/a.csproj"));
    }

    [Fact]
    public void A_project_in_the_root_is_judged_against_the_roots_obj()
    {
        HeadTree tree = Of("OBJ/a.props", "a.csproj");

        Assert.Equal([("OBJ/a.props", "obj/a.props")], tree.ObjFilesInAnotherCase("a.csproj"));
    }

    // ---- the obj buckets (d09s, review 1.4-r15 item 2): one spelling answers from that spelling alone

    [Fact]
    public void A_bucket_of_the_exact_spelling_alone_reports_no_file_however_many_it_holds()
    {
        HeadTree tree = Of("src/a/obj/a.props", "src/a/obj/b.props", "src/a/obj/c.targets", "src/a/a.csproj");

        Assert.Empty(tree.ObjFilesInAnotherCase("src/a/a.csproj"));
    }

    [Fact]
    public void A_bucket_that_mixes_the_exact_spelling_with_two_others_reports_the_others_in_path_order_ignoring_case()
    {
        HeadTree tree = Of("src/a/obj/x.props", "src/a/Obj/z.props", "SRC/a/obj/y.props", "src/a/a.csproj");

        Assert.Equal(
            [("SRC/a/obj/y.props", "src/a/obj/y.props"), ("src/a/Obj/z.props", "src/a/obj/z.props")],
            tree.ObjFilesInAnotherCase("src/a/a.csproj"));
    }

    [Fact]
    public void A_bucket_that_mixes_two_spellings_neither_the_exact_one_reports_every_file()
    {
        HeadTree tree = Of("src/a/OBJ/x.props", "src/a/Obj/y.props", "src/a/a.csproj");

        Assert.Equal(
            [("src/a/OBJ/x.props", "src/a/obj/x.props"), ("src/a/Obj/y.props", "src/a/obj/y.props")],
            tree.ObjFilesInAnotherCase("src/a/a.csproj"));
    }

    [Fact]
    public void A_bucket_of_one_spelling_that_is_not_the_exact_one_reports_every_file()
    {
        HeadTree tree = Of("src/a/OBJ/x.props", "src/a/OBJ/y.props", "src/a/OBJ/z.targets", "src/a/a.csproj");

        Assert.Equal(
            [("src/a/OBJ/x.props", "src/a/obj/x.props"), ("src/a/OBJ/y.props", "src/a/obj/y.props"), ("src/a/OBJ/z.targets", "src/a/obj/z.targets")],
            tree.ObjFilesInAnotherCase("src/a/a.csproj"));
    }

    [Fact]
    public void A_project_directory_spelled_in_another_case_than_a_uniform_bucket_gets_every_file_renamed_under_its_own_spelling()
    {
        HeadTree tree = Of("src/a/obj/x.props", "src/a/obj/y.props", "src/A/a.csproj");

        Assert.Equal(
            [("src/a/obj/x.props", "src/A/obj/x.props"), ("src/a/obj/y.props", "src/A/obj/y.props")],
            tree.ObjFilesInAnotherCase("src/A/a.csproj"));
    }

    [Fact]
    public void Two_projects_whose_directories_differ_in_case_each_judge_the_one_bucket_by_their_own_spelling()
    {
        HeadTree tree = Of("src/a/obj/x.props", "src/A/obj/y.props", "src/a/a.csproj", "src/A/b.csproj");

        Assert.Equal([("src/A/obj/y.props", "src/a/obj/y.props")], tree.ObjFilesInAnotherCase("src/a/a.csproj"));
        Assert.Equal([("src/a/obj/x.props", "src/A/obj/x.props")], tree.ObjFilesInAnotherCase("src/A/b.csproj"));
    }

    [Fact]
    public void Two_projects_in_the_same_directory_get_the_same_answer_from_one_bucket()
    {
        HeadTree tree = Of("src/a/OBJ/x.props", "src/a/a.csproj", "src/a/b.csproj");

        Assert.Equal(tree.ObjFilesInAnotherCase("src/a/a.csproj"), tree.ObjFilesInAnotherCase("src/a/b.csproj"));
        Assert.Equal([("src/a/OBJ/x.props", "src/a/obj/x.props")], tree.ObjFilesInAnotherCase("src/a/b.csproj"));
    }

    [Fact]
    public void A_tree_with_no_obj_files_reports_none()
        => Assert.Empty(Of("src/a/a.csproj", "src/a/other.txt").ObjFilesInAnotherCase("src/a/a.csproj"));

    [Fact]
    public void The_files_of_an_obj_in_another_case_are_not_among_the_evaluated_files()
    {
        HeadTree tree = Of("src/a/OBJ/a.csproj.nuget.g.props", "src/a/a.csproj");

        Assert.Empty(tree.EvaluatedFiles("src/a/a.csproj"));
    }

    // ---- the resolution of a literal import (issue #971)

    [Fact]
    public void A_literal_rest_resolves_against_the_importing_files_own_directory()
    {
        HeadTree tree = Of("a.targets", "src/a/a.targets");

        Assert.Equal("a.targets", tree.ResolvedBlobOf("a.targets", "Directory.Build.targets"));
        Assert.Equal("src/a/a.targets", tree.ResolvedBlobOf("a.targets", "src/a/Directory.Build.targets"));
    }

    [Fact]
    public void The_empty_and_the_dot_segments_are_dropped_and_the_two_dots_pop()
    {
        HeadTree tree = Of("a.targets", "src/a.targets");

        Assert.Equal("src/a.targets", tree.ResolvedBlobOf("./a.targets", "src/Directory.Build.targets"));
        Assert.Equal("a.targets", tree.ResolvedBlobOf("../a.targets", "src/Directory.Build.targets"));
        Assert.Equal("src/a.targets", tree.ResolvedBlobOf("src//./a.targets", "Directory.Build.targets"));
    }

    [Fact]
    public void A_two_dot_that_pops_past_the_root_leaves_the_repository()
    {
        HeadTree tree = Of("a.targets");

        Assert.Null(tree.ResolvedBlobOf("../a.targets", "Directory.Build.targets"));
        Assert.Null(tree.ResolvedBlobOf("../../a.targets", "src/Directory.Build.targets"));
    }

    [Fact]
    public void Only_a_tracked_blob_answers_the_resolution()
    {
        HeadTree tree = Of("src/a.targets");

        Assert.Null(tree.ResolvedBlobOf("missing.targets", "src/Directory.Build.targets"));
    }

    [Fact]
    public void A_tree_entry_that_is_no_blob_answers_the_resolution_with_nothing()
    {
        HeadTree tree = new(
        [
            Blob("a.targets"),
            new GitTreeEntry("040000", GitTreeEntryType.Tree, Oid, Size: null, "dir"),
            new GitTreeEntry("160000", GitTreeEntryType.Commit, Oid, Size: null, "sub"),
        ]);

        Assert.Null(tree.ResolvedBlobOf("dir", "Directory.Build.targets"));
        Assert.Null(tree.ResolvedBlobOf("sub", "Directory.Build.targets"));
    }
}
