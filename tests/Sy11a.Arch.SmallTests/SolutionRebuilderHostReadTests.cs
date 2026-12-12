using Microsoft.CodeAnalysis;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The parent's rebuild of a validated load result (#1369 S2b, <see cref="SolutionRebuilder"/>) reads no key and no included
/// documentation from the host's disk on the result's say-so: the rebuilt compilation options carry no strong-name provider, key
/// file or key container, signed or not; an <c>AssemblyKeyFile</c> or <c>AssemblyKeyName</c> attribute opens nothing; and a doc
/// comment's <c>&lt;include file=...&gt;</c> under documentation mode Diagnose is reported unresolved, never read. The rows split
/// off <see cref="SolutionRebuilderTests"/>, whose helper they share, to keep each class under the coupling limit.
/// </summary>
public sealed class SolutionRebuilderHostReadTests : IDisposable
{
    private readonly LoadResultLab _lab = new();

    public SolutionRebuilderHostReadTests() => File.Copy(typeof(object).Assembly.Location, _lab.Reference, overwrite: true);

    public void Dispose() => _lab.Dispose();

    // #1369: the rebuilt compilation options, as the workspace holds them and as each compilation carries them, have no
    // strong-name provider, key file or key container, with a public key or without: a signed project carries its public key
    // and public-signs, so Roslyn has no provider to read a key from the host's disk through.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheRebuiltOptions_CarryNoStrongNameProviderKeyFileOrKeyContainerAsync(bool withPublicKey)
    {
        byte[] key = typeof(Compilation).Assembly.GetName().GetPublicKey()!;
        Assert.NotEmpty(key);
        if (withPublicKey)
        {
            _lab.App["compile"]!["cryptoPublicKey"] = Convert.ToHexString(key);
        }

        LoadedSolution loaded = await SolutionRebuilderTests.RebuiltAsync(_lab.Accepted());

        CompilationOptions[] options = [.. loaded.Solution.Projects.Select(project => project.CompilationOptions!), .. loaded.Projects.Select(project => project.Compilation.Options)];
        Assert.Equal(4, options.Length);
        Assert.All(options, option =>
        {
            Assert.Null(option.StrongNameProvider);
            Assert.Null(option.CryptoKeyFile);
            Assert.Null(option.CryptoKeyContainer);
        });
        CompilationOptions app = App(loaded).Options;
        byte[] expected = withPublicKey ? key : [];
        Assert.Equal(withPublicKey, app.PublicSign);
        Assert.Equal(expected, app.CryptoPublicKey.ToArray());
    }

    // #1369: a source's AssemblyKeyFile names a FIFO with no writer, which an open for reading would wait on without end; the
    // rebuild, its diagnostics and an emit all finish (within the row's timeout), so no key file is read.
    [Fact(Timeout = 120_000)]
    public async Task AnAssemblyKeyFileAttribute_ReadsNothingAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "mkfifo is Linux's");
        string keyFile = _lab.Combine("planted.snk");
        SpecialFiles.Fifo(keyFile);
        await File.WriteAllTextAsync(_lab.AppSource, "[assembly: System.Reflection.AssemblyKeyFile(\"" + keyFile + "\")]\nnamespace App { public class Thing { } }\n", TestContext.Current.CancellationToken);

        Compilation app = CompiledAndEmitted(await SolutionRebuilderTests.RebuiltAsync(_lab.Accepted()));

        Assert.Null(app.Options.StrongNameProvider);
        Assert.Null(app.Options.CryptoKeyFile);
    }

    // #1369: a source's AssemblyKeyName names a key container; the rebuild has no strong-name provider to open it through, and
    // the rebuild, its diagnostics and an emit all finish (within the row's timeout).
    [Fact(Timeout = 120_000)]
    public async Task AnAssemblyKeyNameAttribute_OpensNoKeyContainerAsync()
    {
        await File.WriteAllTextAsync(_lab.AppSource, "[assembly: System.Reflection.AssemblyKeyName(\"sy11a-planted-container\")]\nnamespace App { public class Thing { } }\n", TestContext.Current.CancellationToken);

        Compilation app = CompiledAndEmitted(await SolutionRebuilderTests.RebuiltAsync(_lab.Accepted()));

        Assert.Null(app.Options.StrongNameProvider);
        Assert.Null(app.Options.CryptoKeyContainer);
    }

    // #1369: with documentation mode Diagnose, a doc comment's <include file=...> names a FIFO with no writer; the rebuild and
    // its diagnostics finish (within the row's timeout), so the file is never opened, and the include is reported unresolved.
    [Fact(Timeout = 120_000)]
    public async Task ADocCommentInclude_IsAWarningThatReadsNothingAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "mkfifo is Linux's");
        string included = _lab.Combine("planted.xml");
        SpecialFiles.Fifo(included);
        _lab.App["parse"]!["documentationMode"] = "Diagnose";
        await File.WriteAllTextAsync(_lab.AppSource, "namespace App\n{\n    /// <include file=\"" + included + "\" path=\"doc/member\"/>\n    public class Thing { }\n}\n", TestContext.Current.CancellationToken);

        Compilation app = App(await SolutionRebuilderTests.RebuiltAsync(_lab.Accepted()));

        // CS1589, "Unable to include XML fragment ... -- File not found": the resolver resolves nothing (found by running the row).
        Diagnostic unresolved = Assert.Single(app.GetDiagnostics(TestContext.Current.CancellationToken), diagnostic => string.Equals(diagnostic.Id, "CS1589", StringComparison.Ordinal));
        Assert.Equal(DiagnosticSeverity.Warning, unresolved.Severity);
        Assert.Equal(2, unresolved.Location.GetLineSpan().StartLinePosition.Line);
        Assert.Equal(_lab.AppSource, unresolved.Location.GetLineSpan().Path);
    }

    private static Compilation App(LoadedSolution loaded) => loaded.Projects.Single(project => project.Name is "App").Compilation;

    // The App compilation's diagnostics and an emit to memory both finish; the compilation is answered for the row's checks.
    private static Compilation CompiledAndEmitted(LoadedSolution loaded)
    {
        Compilation app = App(loaded);
        _ = app.GetDiagnostics(TestContext.Current.CancellationToken);
        using MemoryStream image = new();
        _ = app.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        return app;
    }
}
