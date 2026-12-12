using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// The refusal and skip branches of the `--no-build` staleness walk (#1079), each on a small real tree on disk: an
// unreadable or missing project file, a file that is not XML, a missing import, a conditioned import that is absent,
// imports spelled with an absolute path or a directory property, references declared only in imported props, the
// depth caps, a missing or unreadable folder, and the wording of the "a rebuild cannot fix this" remedy.
[Collection(ConsoleCollection.Name)]
public sealed class BuildSelectionCoverageTests : IDisposable
{
    private static readonly DateTime _old = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _new = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly TempDirectory _repo = new();

    public void Dispose() => _repo.Dispose();

    private static string Touch(string path, DateTime utc)
    {
        File.SetLastWriteTimeUtc(path, utc);
        return path;
    }

    // A test project on disk: project file, one source, a dll newer than every input (all inputs at `_old`).
    private TestProject OnDisk(string name, string body = "", bool withDll = true, string? projectText = null)
    {
        string project = _repo.WriteFile($"{name}/{name}.csproj", projectText ?? $"<Project Sdk=\"Microsoft.NET.Sdk\">{body}</Project>");
        _ = Touch(project, _old);
        _ = Touch(_repo.WriteFile($"{name}/Code.cs", "class C {}"), _old);
        string target = _repo.Combine(name, "bin", $"{name}.dll");
        if (withDll)
        {
            target = Touch(_repo.WriteFile($"{name}/bin/{name}.dll", "x"), _new);
        }

        Directory.SetLastWriteTimeUtc(_repo.Combine(name), _old);
        return new TestProject(name, project, $"{name}/{name}.csproj", target, new TestTierLimit("small", 1, "1m"));
    }

    private static string ReferenceTo(string name) => $"<ItemGroup><ProjectReference Include=\"../{name}/{name}.csproj\" /></ItemGroup>";

    private BuildSelectionResult Reuse(TestProject project, List<AdvisorySignal>? advisories = null)
        => BuildSelection.Reuse([project], _repo.Path, advisories);

    private static ToolProblem Only(BuildSelectionResult result, params string[] pieces)
    {
        ToolProblem problem = Assert.Single(result.EvidenceProblems);
        Assert.Equal("SYT-RUN", problem.Id);
        foreach (string piece in pieces)
        {
            Assert.Contains(piece, problem.Message, StringComparison.Ordinal);
        }

        return problem;
    }

    [Fact]
    public void A_missing_project_file_of_the_test_project_is_refused_and_a_rebuild_cannot_fix_it()
    {
        TestProject project = OnDisk("NoProj.Tests");
        File.Delete(project.ProjectPath);

        ToolProblem problem = Only(
            Reuse(project), "the project file NoProj.Tests/NoProj.Tests.csproj cannot be resolved: it does not exist;",
            "a rebuild cannot fix this: restore it before running with --no-build", "(the test project NoProj.Tests)");

        Assert.DoesNotContain("rebuild before running", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_project_file_that_is_not_xml_is_refused_naming_the_test_project()
    {
        TestProject project = OnDisk("Bad.Tests", projectText: "this is <not xml");

        _ = Only(Reuse(project), "Bad.Tests/Bad.Tests.csproj cannot be resolved: it is not a project file; rebuild before running with --no-build", "(the test project Bad.Tests)");
    }

    [Fact]
    public void A_referenced_project_file_that_is_not_xml_is_refused_naming_who_referenced_it()
    {
        _ = OnDisk("Lib", projectText: "{ json }");
        TestProject project = OnDisk("Ref.Tests", ReferenceTo("Lib"));

        _ = Only(Reuse(project), "the reference Lib/Lib.csproj cannot be resolved: it is not a project file; rebuild before running with --no-build (referenced by Ref.Tests/Ref.Tests.csproj)");
    }

    [Fact]
    public void A_missing_import_names_the_file_and_that_a_rebuild_cannot_fix_it()
    {
        TestProject project = OnDisk("Imp.Tests", "<Import Project=\"../shared/gone.props\" />");

        _ = Only(
            Reuse(project), "the import shared/gone.props cannot be resolved: it does not exist;",
            "a rebuild cannot fix this: restore it before running with --no-build (imported by Imp.Tests/Imp.Tests.csproj)");
    }

    [Fact]
    public void A_conditioned_import_of_an_absent_file_is_not_an_error()
    {
        TestProject project = OnDisk("Cond.Tests", "<Import Project=\"../shared/gone.props\" Condition=\"Exists('../shared/gone.props')\" />");

        BuildSelectionResult result = Reuse(project);

        Assert.Empty(result.EvidenceProblems);
    }

    [Fact]
    public void A_conditioned_reference_to_an_absent_project_is_not_an_error()
    {
        TestProject project = OnDisk(
            "CondRef.Tests", "<ItemGroup><ProjectReference Include=\"../Nope/Nope.csproj\" Condition=\"'$(X)' == '1'\" /></ItemGroup>");

        Assert.Empty(Reuse(project).EvidenceProblems);
    }

    [Fact]
    public void A_blank_include_or_import_is_ignored()
    {
        TestProject project = OnDisk(
            "Blank.Tests", "<Import Project=\" \" /><Import /><ItemGroup><ProjectReference Include=\"\" /><ProjectReference /></ItemGroup>");

        Assert.Empty(Reuse(project).EvidenceProblems);
    }

    [Fact]
    public void An_import_that_is_not_xml_is_refused_naming_the_file()
    {
        _ = Touch(_repo.WriteFile("shared/plain.props", "plain text"), _old);
        TestProject project = OnDisk("Plain.Tests", "<Import Project=\"../shared/plain.props\" />");

        _ = Only(Reuse(project), "the import shared/plain.props cannot be resolved: it is not a project file; rebuild before running with --no-build (imported by Plain.Tests/Plain.Tests.csproj)");
    }

    [Fact]
    public void An_implicit_directory_file_that_is_not_xml_is_refused_naming_the_file()
    {
        TestProject project = OnDisk("Dir.Tests");
        _ = Touch(_repo.WriteFile("Directory.Build.props", "not xml <"), _old);

        _ = Only(Reuse(project), "the import Directory.Build.props cannot be resolved: it is not a project file;", "(imported by Dir.Tests/Dir.Tests.csproj)");
    }

    [Theory]
    [InlineData("Abs.Tests", "<Import Project=\"{absolute}\" />")]
    [InlineData("Prop.Tests", "<Import Project=\"$(MSBuildThisFileDirectory)../shared/this.props\" /><Import Project=\"$(MSBuildProjectDirectory)/local.props\" />")]
    public void An_import_spelled_with_an_absolute_path_or_the_directory_properties_is_followed(string name, string imports)
    {
        string absolute = Touch(_repo.WriteFile("shared/abs.props", "<Project />"), _new.AddDays(1));
        _ = Touch(_repo.WriteFile("shared/this.props", "<Project />"), _new.AddDays(1));
        _ = Touch(_repo.WriteFile("Prop.Tests/local.props", "<Project />"), _old);
        TestProject project = OnDisk(name, imports.Replace("{absolute}", absolute, StringComparison.Ordinal));

        _ = Only(Reuse(project), name);
    }

    [Fact]
    public void A_newer_file_imported_by_an_import_makes_the_dll_stale()
    {
        _ = Touch(_repo.WriteFile("shared/deep.props", "<Project />"), _new.AddDays(1));
        _ = Touch(_repo.WriteFile("shared/outer.props", "<Project><Import Project=\"deep.props\" /></Project>"), _old);
        TestProject project = OnDisk("Nest.Tests", "<Import Project=\"../shared/outer.props\" />");

        _ = Only(Reuse(project), "Nest.Tests");
    }

    [Fact]
    public void A_reference_declared_only_in_an_imported_file_is_a_skipped_edge_in_the_advisory()
    {
        _ = Touch(
            _repo.WriteFile("shared/refs.props", "<Project><ItemGroup><ProjectReference Include=\"../A/A.csproj\" /><ProjectReference Include=\"../B/B.csproj\" /><ProjectReference /></ItemGroup></Project>"),
            _old);
        TestProject project = OnDisk("Edge.Tests", "<Import Project=\"../shared/refs.props\" />");
        List<AdvisorySignal> advisories = [];

        BuildSelectionResult result = Reuse(project, advisories);

        Assert.Empty(result.EvidenceProblems);
        AdvisorySignal only = Assert.Single(advisories);
        Assert.Equal("SYT-RUN-ADVISORY", only.Kind);
        Assert.Equal(
            "the staleness walk of --no-build skipped 2 comparison edges (report only): "
            + "the ProjectReference of an imported file is not followed: shared/refs.props (../A/A.csproj); "
            + "the ProjectReference of an imported file is not followed: shared/refs.props (../B/B.csproj); "
            + "the assemblies behind them were not compared for staleness",
            only.Message);
    }

    [Fact]
    public void A_single_skipped_edge_is_worded_in_the_singular()
    {
        _ = OnDisk("Lib");
        File.Move(_repo.Combine("Lib", "bin", "Lib.dll"), _repo.Combine("Lib", "bin", "Custom.Name.dll"));
        TestProject project = OnDisk("Single.Tests", ReferenceTo("Lib"));
        List<AdvisorySignal> advisories = [];

        _ = Reuse(project, advisories);

        Assert.Equal(
            "the staleness walk of --no-build skipped 1 comparison edge (report only): "
            + "no dll under bin matching the project file name: Lib/Lib.csproj; the assembly behind it was not compared for staleness",
            Assert.Single(advisories).Message);
    }

    [Fact]
    public void A_referenced_project_that_was_never_built_is_refused_with_the_rebuild_remedy_and_is_no_skipped_edge()
    {
        _ = OnDisk("Lib", withDll: false);
        TestProject project = OnDisk("Unbuilt.Tests", ReferenceTo("Lib"));
        List<AdvisorySignal> advisories = [];

        BuildSelectionResult result = Reuse(project, advisories);

        _ = Only(result, "the folder Lib/bin cannot be resolved: it does not exist; rebuild before running with --no-build");
        Assert.Empty(advisories);
    }

    private static string DeepDirectory(string root) => string.Join('/', [root, .. Enumerable.Repeat("d", 36)]);

    [Fact]
    public void A_project_tree_deeper_than_the_cap_is_a_skipped_edge_in_the_advisory()
    {
        TestProject project = OnDisk("Deep.Tests");
        _ = Touch(_repo.WriteFile($"{DeepDirectory("Deep.Tests")}/x.cs", "class D {}"), _old);
        List<AdvisorySignal> advisories = [];

        _ = Reuse(project, advisories);

        AdvisorySignal only = Assert.Single(advisories);
        Assert.Contains("the depth cap stopped the input walk: Deep.Tests/", only.Message, StringComparison.Ordinal);
        Assert.Contains("1 comparison edge (report only)", only.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bin_tree_deeper_than_the_cap_is_a_skipped_edge_in_the_advisory()
    {
        _ = OnDisk("Lib");
        _ = Touch(_repo.WriteFile($"{DeepDirectory("Lib/bin")}/x.txt", "x"), _old);
        TestProject project = OnDisk("DeepBin.Tests", ReferenceTo("Lib"));
        List<AdvisorySignal> advisories = [];

        _ = Reuse(project, advisories);

        AdvisorySignal only = Assert.Single(advisories);
        Assert.Contains("the depth cap stopped the bin walk: Lib/bin/", only.Message, StringComparison.Ordinal);
    }

    [Fact]
    [SupportedOSPlatform("linux")]
    public void A_folder_that_cannot_be_read_is_refused_and_a_rebuild_cannot_fix_it()
    {
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "a privileged process can read any folder");
        TestProject project = OnDisk("Locked.Tests");
        string locked = _repo.Combine("Locked.Tests", "secret");
        _ = Directory.CreateDirectory(locked);
        Directory.SetLastWriteTimeUtc(locked, _old);
        Directory.SetLastWriteTimeUtc(_repo.Combine("Locked.Tests"), _old);
        File.SetUnixFileMode(locked, UnixFileMode.None);
        try
        {
            ToolProblem problem = Only(
                Reuse(project), "the folder Locked.Tests/secret cannot be resolved: it cannot be read;",
                "a rebuild cannot fix this: make it readable before running with --no-build");

            Assert.DoesNotContain("rebuild before running", problem.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void A_global_json_older_than_the_dll_does_not_refuse_and_one_newer_does()
    {
        TestProject project = OnDisk("Sdk.Tests");
        _ = Touch(_repo.WriteFile("global.json", "{}"), _old);
        Assert.Empty(Reuse(project).EvidenceProblems);

        _ = Touch(_repo.Combine("global.json"), _new.AddDays(1));
        _ = Only(BuildSelection.Reuse([project], _repo.Path), "Sdk.Tests");
    }

    [Fact]
    public void A_referenced_project_with_a_newer_directory_file_above_it_has_a_stale_dll()
    {
        _ = OnDisk("Lib");
        TestProject project = OnDisk("Above.Tests", ReferenceTo("Lib"));
        _ = Touch(_repo.WriteFile("Directory.Build.props", "<Project />"), _new.AddDays(1));

        BuildSelectionResult result = Reuse(project);

        Assert.Equal(2, result.EvidenceProblems.Count);
        Assert.Contains(result.EvidenceProblems, static problem => problem.Message.Contains("the assembly of Lib/Lib.csproj is older than its inputs; rebuild before running with --no-build (referenced by Above.Tests)", StringComparison.Ordinal));
    }

    // The dual-entry refusal (#1533). The dispatch word of xunit.v3's dual entry point is built from two fragments so
    // that this assembly, itself an MTP-only xunit.v3 host, never carries the literal in its own user-string heap.
    private static readonly string _dispatchWord = string.Concat("--internal-", "msbuild-node");

    // Byte-level fixture: padding, `middle`, padding, written over the dll of `project` (newer than every input).
    private static void WriteBytes(TestProject project, byte[] middle)
    {
        byte[] body = [.. "MZ-padding-"u8, .. middle, .. "-trailing"u8];
        File.WriteAllBytes(project.TargetPath, body);
        _ = Touch(project.TargetPath, _new);
    }

    // The same, with the UTF-16 encoding of `text` as the middle: how a .NET user string sits in the assembly.
    private static void WriteAssembly(TestProject project, string text) => WriteBytes(project, System.Text.Encoding.Unicode.GetBytes(text));

    private static void AssertDualEntryRefusal(ToolProblem problem, string name)
    {
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.Contains($"the test assembly of {name} does not start on MTP when run directly", problem.Message, StringComparison.Ordinal);
        Assert.Contains("-p:UseMicrosoftTestingPlatformRunner=true", problem.Message, StringComparison.Ordinal);
        Assert.Contains("before running with --no-build", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_assembly_carrying_the_utf16_dispatch_word_is_refused_naming_the_mtp_runner_property_byte_level_fixture()
    {
        TestProject project = OnDisk("Dual.Tests");
        WriteAssembly(project, _dispatchWord);
        List<AdvisorySignal> advisories = [];

        BuildSelectionResult result = Reuse(project, advisories);

        AssertDualEntryRefusal(Assert.Single(result.EvidenceProblems), "Dual.Tests");
        Assert.Empty(advisories);
        Assert.Null(result.FailedBuild);
    }

    [Fact]
    public void The_dual_entry_refusal_is_one_problem_per_assembly_and_leaves_the_other_assemblies_unrefused_byte_level_fixture()
    {
        TestProject dual = OnDisk("Dual.Tests");
        WriteAssembly(dual, _dispatchWord);
        TestProject plain = OnDisk("Plain.Tests");
        WriteBytes(plain, []);

        BuildSelectionResult result = BuildSelection.Reuse([dual, plain], _repo.Path);

        AssertDualEntryRefusal(Assert.Single(result.EvidenceProblems), "Dual.Tests");
    }

    [Fact]
    public void The_dual_entry_refusal_does_not_replace_the_staleness_check_byte_level_fixture()
    {
        TestProject project = OnDisk("DualStale.Tests");
        WriteAssembly(project, _dispatchWord);
        _ = Touch(project.TargetPath, _old.AddDays(-1));
        _ = Touch(project.ProjectPath, _new);

        BuildSelectionResult result = Reuse(project);

        Assert.Equal(2, result.EvidenceProblems.Count);
        AssertDualEntryRefusal(result.EvidenceProblems[0], "DualStale.Tests");
        Assert.Equal("SYT-RUN", result.EvidenceProblems[1].Id);
        Assert.Contains("is older than its inputs; rebuild before running with --no-build", result.EvidenceProblems[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_assembly_without_the_dispatch_word_is_not_refused_and_the_staleness_check_still_runs_byte_level_fixture()
    {
        TestProject project = OnDisk("MtpOnly.Tests");
        WriteAssembly(project, "-automated");

        Assert.Empty(Reuse(project).EvidenceProblems);

        _ = Touch(project.ProjectPath, _new.AddDays(1));
        _ = Only(Reuse(project), "MtpOnly.Tests", "is older than its inputs; rebuild before running with --no-build");
    }

    [Fact]
    public void Only_the_utf16_encoding_of_the_dispatch_word_is_a_match_byte_level_fixture()
    {
        TestProject utf8 = OnDisk("Utf8.Tests");
        WriteBytes(utf8, System.Text.Encoding.UTF8.GetBytes(_dispatchWord));
        TestProject truncated = OnDisk("Truncated.Tests");
        WriteAssembly(truncated, _dispatchWord[..^1]);

        Assert.Empty(Reuse(utf8).EvidenceProblems);
        Assert.Empty(Reuse(truncated).EvidenceProblems);
    }

    [Fact]
    public void A_missing_target_is_the_not_built_problem_and_never_the_dual_entry_refusal()
    {
        TestProject project = OnDisk("Gone.Tests", withDll: false);

        ToolProblem problem = Only(Reuse(project), "the tree is not built at this SHA", "Gone.Tests/bin/Gone.Tests.dll is missing");

        Assert.DoesNotContain("UseMicrosoftTestingPlatformRunner", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_target_that_cannot_be_read_is_not_refused_as_dual_entry_byte_level_fixture()
    {
        TestProject project = OnDisk("Busy.Tests");
        WriteAssembly(project, _dispatchWord);

        // An exclusive handle makes the walk's read fail with an IOException (the sharing violation .NET enforces on Unix too).
        using FileStream exclusive = new(project.TargetPath, FileMode.Open, FileAccess.Read, FileShare.None);
        BuildSelectionResult result = Reuse(project);

        Assert.DoesNotContain(result.EvidenceProblems, static problem => problem.Message.Contains("UseMicrosoftTestingPlatformRunner", StringComparison.Ordinal));
        Assert.Empty(result.EvidenceProblems);
    }

    [Fact]
    [SupportedOSPlatform("linux")]
    public void A_target_without_read_permission_is_not_refused_as_dual_entry_byte_level_fixture()
    {
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "a privileged process can read any file");
        TestProject project = OnDisk("Denied.Tests");
        WriteAssembly(project, _dispatchWord);
        File.SetUnixFileMode(project.TargetPath, UnixFileMode.None);
        try
        {
            BuildSelectionResult result = Reuse(project);

            Assert.DoesNotContain(result.EvidenceProblems, static problem => problem.Message.Contains("UseMicrosoftTestingPlatformRunner", StringComparison.Ordinal));
        }
        finally
        {
            File.SetUnixFileMode(project.TargetPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    // Real built binary: this test project's own assembly, an xunit.v3 host built with UseMicrosoftTestingPlatformRunner=true
    // (Directory.Build.targets sets it for every project declaring Sy11aTestTier), is the MTP-only entry-point shape.
    [Fact]
    public void A_real_built_mtp_only_xunit_v3_assembly_is_not_refused_real_binary()
    {
        TestProject project = OnDisk("Real.Tests");
        File.Copy(typeof(BuildSelectionCoverageTests).Assembly.Location, project.TargetPath, overwrite: true);
        _ = Touch(project.TargetPath, _new);

        Assert.Empty(Reuse(project).EvidenceProblems);
    }

    [Fact]
    public void A_referenced_project_with_a_newer_explicit_import_has_a_stale_dll()
    {
        _ = Touch(_repo.WriteFile("shared/lib.props", "<Project />"), _new.AddDays(1));
        _ = OnDisk("Lib", "<Import Project=\"../shared/lib.props\" />");
        TestProject project = OnDisk("LibImp.Tests", ReferenceTo("Lib"));

        BuildSelectionResult result = Reuse(project);

        Assert.Contains(result.EvidenceProblems, static problem => problem.Message.Contains("the assembly of Lib/Lib.csproj is older than its inputs", StringComparison.Ordinal));
    }
}
