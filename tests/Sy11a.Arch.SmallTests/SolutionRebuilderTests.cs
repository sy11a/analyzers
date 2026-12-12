using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The parent's rebuild of a validated load result (#1369 S2b, <see cref="SolutionRebuilder"/>) over the files of a
/// <see cref="LoadResultLab"/> whose metadata reference is the runtime's core library: the rebuilt projects carry the gate's
/// resolvers that resolve nothing and the replay as their one analyzer reference; a Regular document's <c>#load</c> or <c>#r</c>
/// is an error that reads nothing; a short replay and a vanished document are SY-LOAD; the read failures name the
/// ordinal-smallest path; and one metadata file referenced with different aliases is one image.
/// </summary>
public sealed class SolutionRebuilderTests : IDisposable
{
    private readonly LoadResultLab _lab = new();

    public SolutionRebuilderTests() => File.Copy(typeof(object).Assembly.Location, _lab.Reference, overwrite: true);

    public void Dispose() => _lab.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<LoadOutcome> RebuildAsync(ValidatedLoadResult result)
    {
        LoadOutcome outcome = await SolutionRebuilder.RebuildAsync(result, packagesFolder: null, Token);
        return outcome;
    }

    internal static async Task<LoadedSolution> RebuiltAsync(ValidatedLoadResult result)
    {
        LoadOutcome outcome = await RebuildAsync(result);
        Assert.True(outcome is LoadOutcome.Ok, outcome is LoadOutcome.Failed failed ? $"{failed.RuleId}: {failed.Reason}" : outcome.ToString());
        return ((LoadOutcome.Ok)outcome).Solution;
    }

    private static LoadOutcome.Failed AssertLoadFailure(LoadOutcome outcome, string words)
    {
        LoadOutcome.Failed failure = Assert.IsType<LoadOutcome.Failed>(outcome);
        Assert.Equal(LoadOutcome.LoadRuleId, failure.RuleId);
        Assert.Contains(words, failure.Reason, StringComparison.Ordinal);
        return failure;
    }

    // The validated result with App's project replaced by `change` of it.
    private static ValidatedLoadResult WithApp(ValidatedLoadResult result, Func<ValidatedProject, ValidatedProject> change)
        => ValidatedLoadResult.Create([change(result.Projects[0]), .. result.Projects.Skip(1)], result.Warnings, result.Evaluation);

    // M1: the compilation options of every rebuilt project, as the workspace holds them, are the gate's: resolvers that resolve
    // nothing and Roslyn's default identity comparer (the base commit had no resolver of its own).
    [Fact]
    public async Task TheRebuiltProjects_CarryTheResolversThatResolveNothingAsync()
    {
        LoadedSolution loaded = await RebuiltAsync(_lab.Accepted());

        Assert.Equal(2, loaded.Projects.Count);
        Assert.All(loaded.Solution.Projects, project =>
        {
            CompilationOptions options = project.CompilationOptions!;
            Assert.Same(RebuildResolvers.Source, options.SourceReferenceResolver);
            Assert.Same(RebuildResolvers.Metadata, options.MetadataReferenceResolver);
            Assert.Same(RebuildResolvers.Xml, options.XmlReferenceResolver);
            Assert.Same(AssemblyIdentityComparer.Default, options.AssemblyIdentityComparer);
            Assert.Equal(SourceCodeKind.Regular, project.ParseOptions!.Kind);
            Assert.All(project.Documents, document => Assert.Equal(SourceCodeKind.Regular, document.SourceCodeKind));
        });
        Assert.All(loaded.Projects, project => Assert.Same(RebuildResolvers.Source, project.Compilation.Options.SourceReferenceResolver));
    }

    // M1: a Regular document that names a host file with `#load` and `#r` is an error at each directive, and the rebuild never
    // opens the file: each names a FIFO with no writer, which an open for reading would wait on without end, so the rebuild
    // finishing at all (within the row's timeout) shows no read. A control row: the base commit parsed Regular here too.
    [Fact(Timeout = 120_000)]
    public async Task ALoadOrReferenceDirectiveInARegularDocument_IsAnErrorThatReadsNothingAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "mkfifo is Linux's");
        string script = _lab.Combine("script.csx");
        string assembly = _lab.Combine("planted.dll");
        SpecialFiles.Fifo(script);
        SpecialFiles.Fifo(assembly);
        await File.WriteAllTextAsync(_lab.AppSource, "#load \"" + script + "\"\n#r \"" + assembly + "\"\nnamespace App { public class Thing { } }\n", TestContext.Current.CancellationToken);

        LoadedSolution loaded = await RebuiltAsync(_lab.Accepted());

        Compilation app = loaded.Projects.Single(project => project.Name is "App").Compilation;
        Diagnostic[] errors = [.. app.GetDiagnostics(Token).Where(diagnostic => diagnostic.Severity is DiagnosticSeverity.Error && diagnostic.Location.IsInSource)];
        Assert.Contains(errors, error => error.Location.GetLineSpan().StartLinePosition.Line is 0);
        Assert.Contains(errors, error => error.Location.GetLineSpan().StartLinePosition.Line is 1);
        Assert.DoesNotContain(app.References, reference => string.Equals(reference.Display, assembly, StringComparison.Ordinal));
        _ = Assert.Single(app.SyntaxTrees, tree => string.Equals(tree.FilePath, _lab.AppSource, StringComparison.Ordinal));
    }

    // The rebuild's invariant: every rebuilt project carries exactly one analyzer reference, the gate's replay, and the replay
    // check tells it from any other reference.
    [Fact]
    public async Task EveryRebuiltProject_CarriesTheReplayAlone_AndTheCheckRefusesAnyOtherAsync()
    {
        LoadedSolution loaded = await RebuiltAsync(_lab.Accepted());

        Assert.All(loaded.Solution.Projects, project => Assert.True(GeneratorReplayReference.IsReplay(Assert.Single(project.AnalyzerReferences)), project.Name));
        Assert.False(GeneratorReplayReference.IsReplay(new AnalyzerFileReference(_lab.Reference, new NoAssemblyLoader())));
        Assert.False(GeneratorReplayReference.IsReplay(new AnalyzerImageReference([])));
    }

    // Two recorded documents under one hint: the replay's AddSource fails, which Roslyn reports as a generator warning only, so
    // fewer documents come back than were recorded. SY-LOAD naming the project, never a rebuild that silently lost them.
    [Fact]
    public async Task AShortReplay_IsSyLoadAsync()
    {
        ValidatedLoadResult result = WithApp(_lab.Accepted(), app => app with { Generated = [new ReplayedSource("Gen/Ns.G/h.cs", "// one\n"), new ReplayedSource("Gen/Ns.G/h.cs", "// two\n")] });

        _ = AssertLoadFailure(await RebuildAsync(result), "project App: the generator replay produced 0 of the 2 recorded generated documents");
    }

    // A recorded document is replayed as a source-generated document, counted, and the rebuild is accepted.
    [Fact]
    public async Task AFullReplay_IsAcceptedAsync()
    {
        ValidatedLoadResult result = WithApp(_lab.Accepted(), app => app with { Generated = [new ReplayedSource("Gen/Ns.G/h.cs", "namespace App { internal static class Generated { } }\n")] });

        LoadedSolution loaded = await RebuiltAsync(result);

        Project app = loaded.Solution.Projects.Single(project => project.Name is "App");
        _ = Assert.Single(await app.GetSourceGeneratedDocumentsAsync(Token));
    }

    // A document validated as a regular file and gone before the rebuild reads it is SY-LOAD naming it, never compiled as empty.
    [Fact]
    public async Task AVanishedDocument_IsSyLoadAsync()
    {
        ValidatedLoadResult result = _lab.Accepted();
        File.Delete(_lab.CoreSource);

        _ = AssertLoadFailure(await RebuildAsync(result), "the rebuild of the loaded solution failed: could not read " + _lab.CoreSource + ": ");
    }

    // Two vanished documents, parsed in parallel: the message names the ordinal-smallest path, whatever order they failed in.
    [Fact]
    public async Task TwoVanishedDocuments_NameTheOrdinalSmallestPathAsync()
    {
        ValidatedLoadResult result = _lab.Accepted();
        File.Delete(_lab.AppSource);
        File.Delete(_lab.CoreSource);

        LoadOutcome.Failed failure = AssertLoadFailure(await RebuildAsync(result), "could not read ");

        string first = string.CompareOrdinal(_lab.AppSource, _lab.CoreSource) < 0 ? _lab.AppSource : _lab.CoreSource;
        Assert.Contains("the rebuild of the loaded solution failed: could not read " + first + ": ", failure.Reason, StringComparison.Ordinal);
    }

    // #1369 review minor 4: First is the failure of the ordinal-smallest path, not the first one recorded; the same path twice
    // gives its ordinal-smallest message. On the base commit Add took the message alone and First was the first recorded.
    [Fact]
    public void TheFirstReadFailure_IsThatOfTheOrdinalSmallestPath()
    {
        RebuildReadFailures failures = new();
        Assert.False(failures.Any);
        Assert.Equal(string.Empty, failures.First);

        failures.Add("/repo/b.cs", "could not read /repo/b.cs");
        failures.Add("/repo/B.cs", "could not read /repo/B.cs");
        failures.Add("/repo/a.cs", "could not read /repo/a.cs: second");
        failures.Add("/repo/a.cs", "could not read /repo/a.cs: first");

        Assert.True(failures.Any);
        Assert.Equal("could not read /repo/B.cs", failures.First);
    }

    // One metadata file read once: the same aliases give the same reference, other aliases a reference over the same image with
    // that project's own aliases and embed flag.
    [Fact]
    public void OneFileWithDifferentAliases_IsOneImageWithEachProjectsAliases()
    {
        RebuildMetadataReferences references = new();
        string path = _lab.Reference;

        PortableExecutableReference plain = (PortableExecutableReference)references.Get(new ValidatedMetadataReference(path, [], EmbedInteropTypes: false), "App");
        PortableExecutableReference again = (PortableExecutableReference)references.Get(new ValidatedMetadataReference(path, [], EmbedInteropTypes: false), "Core");
        PortableExecutableReference aliased = (PortableExecutableReference)references.Get(new ValidatedMetadataReference(path, ["Legacy"], EmbedInteropTypes: false), "Core");

        Assert.Same(plain, again);
        Assert.NotSame(plain, aliased);
        Assert.Empty(plain.Properties.Aliases);
        Assert.Equal(["Legacy"], aliased.Properties.Aliases, StringComparer.Ordinal);
        Assert.Equal(plain.GetMetadataId(), aliased.GetMetadataId());
    }

    // A loader for a reference the replay check must refuse by its path alone: it loads nothing.
    private sealed class NoAssemblyLoader : IAnalyzerAssemblyLoader
    {
        public void AddDependencyLocation(string fullPath)
        {
        }

        public System.Reflection.Assembly LoadFromPath(string fullPath) => throw new InvalidOperationException("the row loads no analyzer assembly: " + fullPath);
    }
}
