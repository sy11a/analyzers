using System.Runtime.Versioning;
using System.Text.Json.Nodes;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// <see cref="LoadResultValidator"/> through <see cref="LoadResultReader"/> (#1369 S2b, plan section 1.3): the strings (no control,
/// format or separator character in a name or a path: SY-LOAD, quoted neutralised), the paths (absolute, normalized, under the
/// allowed roots of their scope, through links, regular files where the parent reads them: SY-LOAD; an index the table does not
/// hold: SY-SANDBOX), the structure (unique ids, known references, no cycle: SY-SANDBOX; a non-C# project and a project the
/// solution lists but the result lacks: SY-LOAD) and the load diagnostics. Each row pins the rule id the implementation gives.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class LoadResultValidatorTests : IDisposable
{
    private const string Sandbox = LoadOutcome.SandboxRuleId;

    private const string Load = LoadOutcome.LoadRuleId;

    private const string Unclean = "holds a control, format or separator character: ";

    private readonly LoadResultLab _lab = new();

    public void Dispose() => _lab.Dispose();

    // NUL, a C0 control, ESC, DEL, a C1 control, the line and paragraph separators, a bidi override and isolate, a zero-width
    // joiner (a format character).
    public static TheoryData<string> Refused => ["\u0000", "\u0001", "\u001b", "\u007f", "\u0085", "\u2028", "\u2029", "\u202e", "\u2067", "\u200d"];

    [Theory]
    [MemberData(nameof(Refused))]
    public void AProjectNameWithARefusedCharacter_IsSyLoadAndQuotedNeutralised(string character)
    {
        _lab.App["name"] = "Ap" + character + "p";

        LoadOutcome.Failed failure = _lab.Refused(Load, "a project name " + Unclean);

        Assert.DoesNotContain(character, failure.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void APathWithARefusedCharacter_IsSyLoad(string character)
    {
        _lab.Paths[1] = _lab.Repository + "/App/Th" + character + "ing.cs";

        LoadOutcome.Failed failure = _lab.Refused(Load, "a document of App " + Unclean);

        Assert.DoesNotContain(character, failure.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("assemblyName", "the assembly name of App ")]
    [InlineData("language", "the language of App ")]
    public void AnotherNameWithABidiOverride_IsSyLoad(string member, string what)
    {
        _lab.App[member] = "C\u202e#";

        _ = _lab.Refused(Load, what + Unclean);
    }

    [Fact]
    public void AnEmptyProjectName_IsRefused()
    {
        _lab.App["name"] = string.Empty;

        _ = _lab.Refused(Sandbox, "a project name is empty");
    }

    [Fact]
    public void AFolderWithAControlCharacter_IsSyLoad()
    {
        _lab.App["documents"]![0]!["folders"] = new JsonArray("Sub\u0007");

        _ = _lab.Refused(Load, "a folder of a document of App " + Unclean);
    }

    // Display-only text is not refused for its characters: a warning's message and project come through neutralised.
    [Fact]
    public void AWarning_IsKeptNeutralised()
    {
        _lab.Json["diagnostics"] = new JsonArray(new JsonObject { ["kind"] = "Warning", ["message"] = "found \u001b[2Jit\u202e", ["project"] = "A\u0007pp" });

        LoadDiagnostic warning = Assert.Single(_lab.Accepted().Warnings);

        Assert.Equal(LoadDiagnosticKind.Warning, warning.Kind);
        Assert.StartsWith("found ", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain('\u001b', warning.Message);
        Assert.DoesNotContain('\u202e', warning.Message);
        Assert.DoesNotContain('\u0007', warning.Project!);
    }

    [Fact]
    public void AFailureDiagnosticInAnOkResult_IsRefused()
    {
        _lab.Json["diagnostics"] = new JsonArray(new JsonObject { ["kind"] = "Failure", ["message"] = "m", ["project"] = null });

        _ = _lab.Refused(Sandbox, "an Ok result carries a load diagnostic that is missing or not a warning");
    }

    // Relative, a '.' or '..' segment, a doubled or trailing separator: not the normalized absolute spelling.
    [Theory]
    [InlineData("App/Thing.cs")]
    [InlineData("/./App/Thing.cs")]
    [InlineData("/../repo/App/Thing.cs")]
    [InlineData("//App/Thing.cs")]
    [InlineData("/App/")]
    public void APathNotAbsoluteAndNormalized_IsSyLoad(string spelling)
    {
        _lab.Paths[1] = spelling[0] is '/' ? _lab.Repository + spelling : spelling;

        _ = _lab.Refused(Load, "is not an absolute, normalized path");
    }

    [Fact]
    public void ADocumentOutsideTheRoots_IsSyLoad()
    {
        _lab.Paths[1] = _lab.WriteFile("outside/Thing.cs", "class Outside { }\n");

        _ = _lab.Refused(Load, "a document of App " + _lab.Paths[1]!.GetValue<string>() + " lies outside the allowed roots (");
    }

    [Fact]
    public void AMetadataReferenceOutsideTheRoots_IsSyLoad()
    {
        _lab.Paths[4] = _lab.WriteFile("outside/ref.dll", "x");

        _ = _lab.Refused(Load, "a metadata reference of App ");
    }

    // The tool inputs may lie in the packages folder (contentFiles, package references) and the dotnet root (the ref packs).
    [Fact]
    public void ToolInputsUnderThePackagesFolderAndTheDotnetRoot_AreAccepted()
    {
        _lab.Paths[1] = _lab.WriteFile("packages/fixture/1.0.0/contentFiles/cs/any/Content.cs", "class Content { }\n");
        _lab.App["analyzerConfigDocuments"] = new JsonArray(new JsonObject { ["path"] = _lab.AddPath(_lab.WriteFile("dotnet/sdk/x/analysislevel.globalconfig", "is_global = true\n")), ["folders"] = new JsonArray() });

        ValidatedProject app = _lab.Accepted().Projects[0];

        Assert.Equal(_lab.Paths[1]!.GetValue<string>(), Assert.Single(app.Documents).Path);
        _ = Assert.Single(app.AnalyzerConfigDocuments);
    }

    // A project file and a project-reference target are held to the repository alone.
    [Fact]
    public void AProjectFileInThePackagesFolder_IsSyLoad()
    {
        _lab.Paths[2] = _lab.WriteFile("packages/fixture/1.0.0/Core.csproj", "<Project />\n");

        _ = _lab.Refused(Load, "the project file of Core ");
    }

    [Fact]
    public void AnEvaluatedReferenceTargetInThePackagesFolder_IsSyLoad()
    {
        int target = _lab.AddPath(Path.Combine(_lab.Packages, "Elsewhere.csproj"));
        _lab.App["evaluation"]!["references"] = new JsonArray(new JsonObject { ["target"] = target, ["sourceFile"] = 0, ["line"] = 1, ["column"] = 1 });

        _ = _lab.Refused(Load, "the ProjectReference target of App ");
    }

    // A path spelled inside the repository whose link leads out of it: a link escape, refused like an outside path.
    [Fact]
    public void ALinkEscape_IsSyLoad()
    {
        string outside = _lab.WriteFile("outside/Secret.cs", "class Secret { }\n");
        string link = Path.Combine(_lab.Repository, "App", "Linked.cs");
        _ = File.CreateSymbolicLink(link, outside);
        _lab.Paths[1] = link;

        _ = _lab.Refused(Load, "a document of App " + link + " resolves through a link to ");
    }

    [Fact]
    public void ADirectoryLinkEscape_IsSyLoad()
    {
        _ = _lab.WriteFile("outside/dir/Secret.cs", "class Secret { }\n");
        _ = Directory.CreateSymbolicLink(Path.Combine(_lab.Repository, "App", "dir"), _lab.Combine("outside", "dir"));
        _lab.Paths[1] = Path.Combine(_lab.Repository, "App", "dir", "Secret.cs");

        _ = _lab.Refused(Load, " resolves through a link to ");
    }

    // A link inside the roots is followed; the spelled path stays the one the rebuild uses.
    [Fact]
    public void ALinkInsideTheRoots_IsAcceptedAsSpelled()
    {
        string link = Path.Combine(_lab.Repository, "App", "Linked.cs");
        _ = File.CreateSymbolicLink(link, _lab.CoreSource);
        _lab.Paths[1] = link;

        Assert.Equal(link, Assert.Single(_lab.Accepted().Projects[0].Documents).Path);
    }

    [Fact]
    public void AMissingDocument_IsSyLoad()
    {
        _lab.Paths[1] = Path.Combine(_lab.Repository, "App", "Gone.cs");

        _ = _lab.Refused(Load, "a document of App ");
    }

    [Fact]
    public void ADocumentThatIsADirectory_IsSyLoad()
    {
        _lab.Paths[1] = Directory.CreateDirectory(Path.Combine(_lab.Repository, "App", "Folder.cs")).FullName;

        _ = _lab.Refused(Load, "is not a regular file");
    }

    [Fact]
    public void ADocumentThatIsAFifo_IsSyLoad()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "mkfifo is Linux's");
        string fifo = Path.Combine(_lab.Repository, "App", "Pipe.cs");
        SpecialFiles.Fifo(fifo);
        _lab.Paths[1] = fifo;

        _ = _lab.Refused(Load, "a document of App " + fifo + " is not a regular file");
    }

    [Theory]
    [InlineData(5)]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public void AnIndexTheTableDoesNotHold_IsRefused(int index)
    {
        _lab.App["documents"]![0]!["path"] = index;

        _ = _lab.Refused(Sandbox, "which the path table does not hold");
    }

    [Fact]
    public void ADuplicateProjectId_IsRefused()
    {
        _lab.Core["id"] = 0;

        _ = _lab.Refused(Sandbox, "the project id 0 is used twice");
    }

    [Fact]
    public void AReferenceToAnUnknownProjectId_IsRefused()
    {
        _lab.App["projectReferences"]![0]!["projectId"] = 7;

        _ = _lab.Refused(Sandbox, "project App references the project id 7, which the result does not hold");
    }

    [Fact]
    public void ACycle_IsRefused()
    {
        _lab.Core["projectReferences"] = new JsonArray(new JsonObject { ["projectId"] = 0, ["aliases"] = new JsonArray(), ["embedInteropTypes"] = false });

        _ = _lab.Refused(Sandbox, "the project references form a cycle through ");
    }

    [Fact]
    public void ASelfReference_IsRefused()
    {
        _lab.Core["projectReferences"] = new JsonArray(new JsonObject { ["projectId"] = 1, ["aliases"] = new JsonArray(), ["embedInteropTypes"] = false });

        _ = _lab.Refused(Sandbox, "the project references form a cycle through Core and Core");
    }

    [Theory]
    [InlineData("Visual Basic")]
    [InlineData("F#")]
    [InlineData("csharp")]
    public void ANonCSharpProject_IsSyLoad(string language)
    {
        _lab.Core["language"] = language;

        _ = _lab.Refused(Load, $"Cannot open project '{_lab.CoreProject}' because the language '{language}' is not supported");
    }

    [Fact]
    public void AProjectTheSolutionListsButTheResultLacks_IsSyLoad()
    {
        string missing = Path.Combine(_lab.Repository, "Extra", "Extra.csproj");
        _lab.Expected.AddRange([_lab.AppProject, _lab.CoreProject, missing]);

        _ = _lab.Refused(Load, $"the solution lists the project {missing}, which the workspace load result does not hold");
    }

    // A result may hold more than the solution lists (a project file target loads its references).
    [Fact]
    public void AResultWithMoreThanTheSolutionLists_IsAccepted()
    {
        _lab.Expected.Add(_lab.AppProject);

        Assert.Equal(2, _lab.Accepted().Projects.Count);
    }

    // The completeness check against the parent's own read of a .slnx and of a .slnf (SolutionProjectFiles): a project the
    // file lists and the result lacks is SY-LOAD.
    [Theory]
    [InlineData(".slnx")]
    [InlineData(".slnf")]
    public async Task AProjectTheSolutionFileListsButTheResultLacks_IsSyLoadAsync(string kind)
    {
        string extra = _lab.WriteFile("repo/Extra/Extra.csproj", "<Project />\n");
        string solution = _lab.WriteFile("repo/Fixture.slnx", "<Solution>\n  <Project Path=\"App/App.csproj\" />\n  <Project Path=\"Core/Core.csproj\" />\n  <Project Path=\"Extra/Extra.csproj\" />\n</Solution>\n");
        string entry = kind is ".slnx"
            ? solution
            : _lab.WriteFile("repo/Filter.slnf", "{ \"solution\": { \"path\": \"Fixture.slnx\", \"projects\": [ \"App\\\\App.csproj\", \"Extra\\\\Extra.csproj\" ] } }\n");
        IReadOnlyList<string> listed = await SolutionProjectFiles.ListAsync(entry, TestContext.Current.CancellationToken);
        Assert.Contains(extra, listed, StringComparer.Ordinal);
        _lab.Expected.AddRange(listed);

        _ = _lab.Refused(Load, $"the solution lists the project {extra}, which the workspace load result does not hold");
    }

    [Fact]
    public void AnEvaluationOutsideTheLoadOfALoadedProject_IsRefused()
    {
        _lab.Json["evaluatedOutsideLoad"] = new JsonArray(new JsonObject { ["projectFile"] = 0, ["evaluation"] = _lab.App["evaluation"]!.DeepClone() });

        _ = _lab.Refused(Sandbox, $"the project {_lab.AppProject} is evaluated twice");
    }

    [Fact]
    public void AnEvaluationOutsideTheLoadUnderThePackagesFolder_IsSyLoad()
    {
        int file = _lab.AddPath(Path.Combine(_lab.Packages, "Outside.csproj"));
        _lab.Json["evaluatedOutsideLoad"] = new JsonArray(new JsonObject { ["projectFile"] = file, ["evaluation"] = _lab.App["evaluation"]!.DeepClone() });

        _ = _lab.Refused(Load, "a project evaluated outside the load ");
    }

    // An evaluation beyond the loaded set is answered like a loaded one; its file need not exist.
    [Fact]
    public void AnEvaluationOutsideTheLoad_IsAnswered()
    {
        string outside = Path.Combine(_lab.Repository, "Tools", "Tools.csproj");
        JsonObject evaluation = new()
        {
            ["error"] = null,
            ["references"] = new JsonArray(),
            ["properties"] = new JsonObject { [RecordedEvaluation.AnalyzersVersionProperty] = "1.2.3" },
            ["items"] = new JsonObject(),
        };
        _lab.Json["evaluatedOutsideLoad"] = new JsonArray(new JsonObject { ["projectFile"] = _lab.AddPath(outside), ["evaluation"] = evaluation });

        Assert.Equal("1.2.3", _lab.Accepted().Evaluation.GetProperty(outside, RecordedEvaluation.AnalyzersVersionProperty));
    }

    // #1369 S3: a sandboxed load has two packages roots - the run's packages folder the restore downloaded into and the host
    // packages root it read as NuGet's fallback folder - and a tool input under the second is accepted like one under the
    // first. On the base commit LoadResultRoots held one packages folder (the row does not compile there), and a content file
    // a warm host package supplies was outside the roots.
    [Fact]
    public void AToolInputUnderTheHostPackagesRoot_IsAccepted()
    {
        _lab.Paths[1] = _lab.WriteFile("host-packages/fixture/1.0.0/contentFiles/cs/any/Content.cs", "class Content { }\n");

        ValidatedProject app = _lab.Accepted().Projects[0];

        Assert.Equal(_lab.Paths[1]!.GetValue<string>(), Assert.Single(app.Documents).Path);
    }

    // The host packages root widens only the tool inputs: a project file there is held to the repository like one in the run
    // folder.
    [Fact]
    public void AProjectFileInTheHostPackagesRoot_IsSyLoad()
    {
        _lab.Paths[2] = _lab.WriteFile("host-packages/fixture/1.0.0/Core.csproj", "<Project />\n");

        _ = _lab.Refused(Load, "the project file of Core ");
    }
}
