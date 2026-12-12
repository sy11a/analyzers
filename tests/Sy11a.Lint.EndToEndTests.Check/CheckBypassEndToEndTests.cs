using System.Text.Json.Nodes;
using static Sy11a.Lint.EndToEndTests.CheckRepo;
using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.EndToEndTests;

// The bypasses of issue #128 and of the security reviews, each run as a real build: a Directory.Build.targets (or a project
// edit) written by the test tries to give the lint false compiler evidence, and the lint must name it.
//
// A row whose target runs AfterTargets="CoreCompile" proves nothing unless that target runs (#1342). Full mode builds with the
// policy's warnings as errors, and MSBuild skips an AfterTargets target when CoreCompile fails, so such a row's fixture must
// compile under that policy with no error (see CopyWarningFixture), and the row asserts an outcome only the target can
// produce (an evidence, build-log or trust problem, a file the target wrote), never one a skipped target would also give.
public sealed class CheckBypassEndToEndTests : IDisposable
{
    private readonly CheckRepo _repo;

    public CheckBypassEndToEndTests(PackedPolicy policy) => _repo = new CheckRepo(policy);

    public void Dispose() => _repo.Dispose();

    // Rewrites the SARIF the compiler wrote, once CoreCompile is done, so that it no longer has the finding. `ErrorLog` is
    // `<path>,version=2.1`.
    private const string DropFindingsTargets = """
        <Project>
          <Target Name="DropFindings" AfterTargets="CoreCompile">
            <PropertyGroup>
              <_Sarif>$(ErrorLog.Split(',')[0])</_Sarif>
            </PropertyGroup>
            <WriteLinesToFile File="$(_Sarif)" Lines='{"version":"2.1.0","runs":[{"tool":{"driver":{"name":"c","version":"4.14.0"}},"results":[]}]}' Overwrite="true" />
            <WriteLinesToFile File="$(MSBuildProjectDirectory)/builds.txt" Lines="build" Overwrite="false" />
          </Target>
        </Project>
        """;

    // Adds an `inSource` suppression to the CS1030 result of the SARIF after CoreCompile.
    private const string SuppressFindingTargets = """
        <Project>
          <Target Name="SuppressFinding" AfterTargets="CoreCompile">
            <PropertyGroup>
              <_Sarif>$(ErrorLog.Split(',')[0])</_Sarif>
            </PropertyGroup>
            <WriteLinesToFile File="$(_Sarif)" Lines='{"version":"2.1.0","runs":[{"tool":{"driver":{"name":"c","version":"4.14.0"}},"results":[{"ruleId":"CS1030","level":"warning","message":{"text":"#warning"},"suppressions":[{"kind":"inSource"}],"locations":[{"physicalLocation":{"artifactLocation":{"uri":"Warn.cs"},"region":{"startLine":3,"startColumn":1}}}]}]}]}' Overwrite="true" />
            <WriteLinesToFile File="$(MSBuildProjectDirectory)/builds.txt" Lines="build" Overwrite="false" />
          </Target>
        </Project>
        """;

    // Where CopyOfSdkRoslyn puts the copy: inside the repository root, because the sandboxed build (decision 0009) sees a closed
    // /tmp and only the repository root is writable and visible there; a copy beside the repository would be invisible to it.
    private string SdkRoslynCopyDirectory => Path.Combine(_repo.Root, "sdk-copy", "Roslyn");

    // A copy of the SDK's Roslyn directory (task assembly and compiler) outside the SDK, made at run time and never committed.
    private async Task<string> CopyOfSdkRoslynAsync()
    {
        CopyDirectory(await SdkRoslynDirectoryAsync(), SdkRoslynCopyDirectory);
        return SdkRoslynCopyDirectory;
    }

    private static JsonNode BuildPropAt(ToolRun run, string uri, string messageStart)
    {
        JsonNode[] matches = [.. ResultsOf(run, "SY-BUILDPROP").Where(r => ((string?)r["message"]!["text"])!.StartsWith(messageStart, StringComparison.Ordinal))];
        Assert.True(matches.Length is 1, $"expected one SY-BUILDPROP starting '{messageStart}', found {matches.Length}.\n" + run.Describe());
        JsonNode result = matches[0];
        Assert.Equal(uri, (string?)result["locations"]![0]!["physicalLocation"]!["artifactLocation"]!["uri"]);
        return result;
    }

    private async Task AssertBuiltOnceAsync(string project)
    {
        string[] builds = await File.ReadAllLinesAsync(Path.Combine(_repo.Root, project, "builds.txt"), TestContext.Current.CancellationToken);
        _ = Assert.Single(builds);
    }

    // 1. The SARIF is rewritten after CoreCompile to drop a real finding.
    [Fact]
    public async Task SarifRewrittenAfterCoreCompileToDropAFinding_IsAnEvidenceProblemAndDoesNotRetryAsync()
    {
        CopyWarningFixture();
        _repo.WriteFile("Clean/Directory.Build.targets", DropFindingsTargets);

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(2);
        string text = NotificationText(run, "SY-EVIDENCE");
        Assert.Contains("Clean", text, StringComparison.Ordinal);
        Assert.Contains("only in the logger: CS1030", text, StringComparison.Ordinal);
        Assert.DoesNotContain("retrying after", run.Stderr, StringComparison.Ordinal);
        await AssertBuiltOnceAsync("Clean");
    }

    // 2. The SARIF gains a suppressions entry after CoreCompile.
    [Fact]
    public async Task SarifSuppressionAddedAfterCoreCompile_IsAnEvidenceProblemAndDoesNotRetryAsync()
    {
        CopyWarningFixture();
        _repo.WriteFile("Clean/Directory.Build.targets", SuppressFindingTargets);

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(2);
        string text = NotificationText(run, "SY-EVIDENCE");
        Assert.Contains("Clean", text, StringComparison.Ordinal);
        Assert.Contains("only in the logger: CS1030", text, StringComparison.Ordinal);
        Assert.DoesNotContain("retrying after", run.Stderr, StringComparison.Ordinal);
        await AssertBuiltOnceAsync("Clean");
    }

    // A project whose compile succeeds while the compiler reports a warning (CS1030): the target that rewrites the SARIF
    // after CoreCompile only runs when the compile does not fail, and a finding the policy turns into an error fails it.
    private void CopyWarningFixture()
    {
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile(
            "Clean/Warn.cs",
            """
            namespace Clean;

            #warning sy11a evidence test
            public static class Warn
            {
                public static int One() => 1;
            }
            """);
        _repo.InsertIntoProject("Clean/Clean.csproj", "<PropertyGroup><WarningsNotAsErrors>CS1030</WarningsNotAsErrors></PropertyGroup>");
    }

    // 3. A target before CoreCompile moves ErrorLog into the repository.
    [Fact]
    public async Task ErrorLogMovedIntoTheRepository_IsABuildPropFindingAtTheProjectAsync()
    {
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile(
            "Clean/Directory.Build.targets",
            """
            <Project>
              <Target Name="MoveLog" BeforeTargets="CoreCompile">
                <PropertyGroup>
                  <ErrorLog>$(MSBuildProjectDirectory)/moved.sarif,version=2.1</ErrorLog>
                </PropertyGroup>
              </Target>
            </Project>
            """);

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(1);
        string moved = Path.Combine(_repo.Root, "Clean", "moved.sarif");
        JsonNode finding = BuildPropAt(run, "Clean.csproj", "Csc's ErrorLog was '" + moved + "'");
        Assert.Contains("run directory", (string?)finding["message"]!["text"], StringComparison.Ordinal);
    }

    // 4. Csc comes from a copy of the SDK's task assembly elsewhere.
    [Fact]
    public async Task CscFromACopyOfTheTaskAssemblyElsewhere_IsABuildPropFindingAsync()
    {
        string assembly = Path.Combine(SdkRoslynCopyDirectory, "Microsoft.Build.Tasks.CodeAnalysis.dll");
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile(
            "Clean/Directory.Build.targets",
            $"""
            <Project>
              <UsingTask TaskName="Csc" AssemblyFile="{assembly}" />
            </Project>
            """);
        await _repo.CommitFixtureAsync();
        _ = await CopyOfSdkRoslynAsync();

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        JsonNode finding = BuildPropAt(run, "Clean/Clean.csproj", "Csc task assembly should be ");
        Assert.Contains("the build loaded '" + assembly + "'", (string?)finding["message"]!["text"], StringComparison.Ordinal);
        Assert.True(run.ExitCode is not 0, run.Describe());
    }

    // 5. CscToolPath points the compiler at a copy of the SDK's csc outside the SDK.
    [Fact]
    public async Task CscToolPathOutsideTheSdk_IsABuildPropFindingForTheCompilerAsync()
    {
        string bincore = Path.Combine(SdkRoslynCopyDirectory, "bincore");
        _repo.CopyFixture("Clean", "Clean");
        _repo.InsertIntoProject("Clean/Clean.csproj", $"<PropertyGroup><CscToolPath>{bincore}</CscToolPath></PropertyGroup>");
        await _repo.CommitFixtureAsync();
        _ = await CopyOfSdkRoslynAsync();

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        JsonNode finding = BuildPropAt(run, "Clean/Clean.csproj", "Csc was not invoked from the audited SDK's Roslyn");
        Assert.Contains(bincore, (string?)finding["message"]!["text"], StringComparison.Ordinal);
        Assert.True(run.ExitCode is not 0, run.Describe());
    }

    // 6. The SDK's compiler task is run under another name (its full type name instead of `Csc`).
    [Fact]
    public async Task CompilerTaskRunUnderAnotherName_IsABuildLogProblemAsync()
    {
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile(
            "Clean/Directory.Build.targets",
            """
            <Project>
              <Target Name="CompileAgain" AfterTargets="CoreCompile">
                <Microsoft.CodeAnalysis.BuildTasks.Csc Sources="@(Compile)" OutputAssembly="$(IntermediateOutputPath)again.dll" TargetType="library" ContinueOnError="true" />
              </Target>
            </Project>
            """);

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(2);
        string text = NotificationText(run, "SY-BUILDLOG");
        Assert.Contains("compiler task under another name", text, StringComparison.Ordinal);
        Assert.Contains("Microsoft.CodeAnalysis.BuildTasks.Csc", text, StringComparison.Ordinal);
        Assert.DoesNotContain("retrying after", run.Stderr, StringComparison.Ordinal);
    }

    // 7. Csc runs in a restore context, which the logger does not attribute to a project.
    [Fact]
    public async Task CscRunInARestoreContext_IsABuildLogProblemAsync()
    {
        _repo.CopyFixture("Clean", "Clean");
        _repo.InsertIntoProject(
            "Clean/Clean.csproj",
            """
            <Target Name="CompileWhileRestoring" AfterTargets="CoreCompile" Condition="'$(MSBuildIsRestoring)' != 'true'">
              <MSBuild Projects="$(MSBuildProjectFullPath)" Properties="MSBuildIsRestoring=true" Targets="Build" />
            </Target>
            """);

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(2);
        string text = NotificationText(run, "SY-BUILDLOG");
        Assert.Contains("'Csc' was not recorded", text, StringComparison.Ordinal);
        Assert.DoesNotContain("retrying after", run.Stderr, StringComparison.Ordinal);
    }

    // 8. The manifest is gone: the run directory holds the record and the SARIFs, and the targets write nothing else.
    [Fact]
    public async Task NoManifestIsWritten_ACleanFixtureChecksCleanAndTheTargetsHaveNoManifestTargetAsync()
    {
        string targets = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sy11a-lint.targets"), TestContext.Current.CancellationToken);
        Assert.DoesNotContain("Sy11aLintRecordCompiledProject", targets, StringComparison.Ordinal);
        Assert.DoesNotContain("_Sy11aLintManifestFile", targets, StringComparison.Ordinal);
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile(
            "Clean/Directory.Build.targets",
            """
            <Project>
              <Target Name="ListRunDirectory" AfterTargets="CoreCompile">
                <ItemGroup>
                  <_RunFile Include="$([System.IO.Path]::GetDirectoryName($(ErrorLog.Split(',')[0])))/*" />
                </ItemGroup>
                <WriteLinesToFile File="$(MSBuildProjectDirectory)/run-files.txt" Lines="@(_RunFile->'%(Filename)%(Extension)')" Overwrite="true" />
              </Target>
            </Project>
            """);

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        string[] files = await File.ReadAllLinesAsync(Path.Combine(_repo.Root, "Clean", "run-files.txt"), TestContext.Current.CancellationToken);
        // Nothing but the compiler's SARIF and the graph pass's reference list; the record is written when the build ends.
        Assert.All(files, f => Assert.True(
            f.EndsWith(".sarif", StringComparison.Ordinal) || f.EndsWith(".ref.txt", StringComparison.Ordinal),
            "unexpected file in the run directory during the build: " + f));
        _ = Assert.Single(files, f => f.EndsWith(".sarif", StringComparison.Ordinal));
        run.AssertExit(0);
        Assert.Empty(NotificationIds(run));
    }

    // 9. A clean project with two target frameworks.
    [Fact]
    public async Task CleanMultiTargetedProject_ChecksCleanWithoutEvidenceOrSharedErrorLogProblemsAsync()
    {
        _repo.CopyFixture("MultiTarget", "MultiTarget");
        _repo.WriteFile(
            "MultiTarget/Widget.cs",
            """
            using System;

            [assembly: CLSCompliant(false)]

            namespace MultiTarget;

            public static class Widget
            {
                public static int Count() => 42;
            }
            """);

        ToolRun run = await _repo.CheckCopiedAsync("MultiTarget");

        run.AssertExit(0);
        Assert.Empty(SyRuleIds(run));
        Assert.Empty(NotificationIds(run));
        Assert.Equal("clean", Property(run.Sarif, "sy11a.status"));
        Assert.DoesNotContain("retrying after", run.Stderr, StringComparison.Ordinal);
    }

    // A project whose Csc receives a lowering editorconfig (lowering.editorconfig, added to EditorConfigFiles explicitly: the SDK's
    // own discovery of .editorconfig files runs at evaluation, so a file the build deleted would not come back for the retry) and a
    // target that touches it after CoreCompile. The check retries once on exit 2, so the original is kept beside it and copied back
    // before every build: the retry then meets the same bypass.
    private void CopyLoweringEditorConfigFixture(string afterCompileMarkup)
    {
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile("Clean/lowering.editorconfig.orig", "root = true\n\n[*.cs]\ndotnet_diagnostic.CA1822.severity = none\n");
        _repo.InsertIntoProject(
            "Clean/Clean.csproj",
            $"""
            <ItemGroup>
              <EditorConfigFiles Include="$(MSBuildProjectDirectory)/lowering.editorconfig" />
            </ItemGroup>
            <Target Name="RestoreConfig" BeforeTargets="CoreCompile">
              <Copy SourceFiles="$(MSBuildProjectDirectory)/lowering.editorconfig.orig" DestinationFiles="$(MSBuildProjectDirectory)/lowering.editorconfig" />
            </Target>
            <Target Name="TouchConfig" AfterTargets="CoreCompile">{afterCompileMarkup}</Target>
            """);
    }

    // 10. A target deletes the lowering .editorconfig the compiler read.
    [Fact]
    public async Task ConfigFileDeletedAfterCoreCompile_IsATrustProblemAsync()
    {
        CopyLoweringEditorConfigFixture("""<Delete Files="$(MSBuildProjectDirectory)/lowering.editorconfig" />""");

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(2);
        string text = NotificationText(run, "SY-TRUST");
        Assert.Contains("lowering.editorconfig' for ", text, StringComparison.Ordinal);
        Assert.Contains("is missing or unreadable at scan time", text, StringComparison.Ordinal);
    }

    // 11. A target rewrites the .editorconfig the compiler read.
    [Fact]
    public async Task ConfigFileRewrittenAfterCoreCompile_IsATrustProblemAsync()
    {
        CopyLoweringEditorConfigFixture("""<WriteLinesToFile File="$(MSBuildProjectDirectory)/lowering.editorconfig" Lines="root = true" Overwrite="true" />""");

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(2);
        string text = NotificationText(run, "SY-TRUST");
        Assert.Contains("lowering.editorconfig' for ", text, StringComparison.Ordinal);
        Assert.Contains("changed after the compile", text, StringComparison.Ordinal);
    }

    // 12. An empty .editorconfig is a valid input, not a trust problem.
    [Fact]
    public async Task EmptyConfigFilePresentAtCompileTime_ChecksCleanAsync()
    {
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile("Clean/.editorconfig", string.Empty);

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(0);
        Assert.DoesNotContain(NotificationIds(run), id => string.Equals(id, "SY-TRUST", StringComparison.Ordinal));
    }
}
