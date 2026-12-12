using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Sy11a.Test.Tests;

public sealed class CscCompilationInputsTests
{
    [Fact]
    public void Sources_ResolveAgainstTheProjectDirectory_NormalizeBackslashes_AndDropDuplicates()
    {
        CscCompilationInputs inputs = EvidenceFactory.InputsOf(
            EvidenceFactory.Param("Sources", "Program.cs", "sub\\Util.cs", "Program.cs", "/abs/Other.cs", "../Shared/S.cs", "sub/Util.cs"));

        Assert.Equal(
            ["/work/App/Program.cs", "/work/App/sub/Util.cs", "/abs/Other.cs", "/work/Shared/S.cs"],
            inputs.SourcePaths);
    }

    [Fact]
    public void ReferenceAliases_AreSplitAndTrimmed_AndAbsentMetadataGivesNone()
    {
        CscCompilationInputs inputs = EvidenceFactory.InputsOf(
            EvidenceFactory.Param(
                "References",
                EvidenceFactory.Item("a.dll", ("Aliases", "a, b,,")),
                EvidenceFactory.Item("b.dll")));

        Assert.Equal(2, inputs.References.Count);
        Assert.Equal("/work/App/a.dll", inputs.References[0].Path);
        Assert.Equal(["a", "b"], inputs.References[0].Aliases);
        Assert.Empty(inputs.References[1].Aliases);
    }

    [Fact]
    public void AssemblyName_ComesFromOutputAssembly_ElseFromTheProjectFileName()
    {
        CscCompilationInputs withOutput = EvidenceFactory.InputsOf(EvidenceFactory.Param("OutputAssembly", "obj/Debug/Foo.Bar.dll"));
        CscCompilationInputs without = EvidenceFactory.InputsOf();

        Assert.Equal("Foo.Bar", withOutput.AssemblyName);
        Assert.Equal("App", without.AssemblyName);
    }

    [Theory]
    [InlineData("preview", LanguageVersion.Preview)]
    [InlineData("12.0", LanguageVersion.CSharp12)]
    [InlineData("garbage", LanguageVersion.Default)]
    public void LangVersion_IsParsed(string spec, LanguageVersion expected)
    {
        CscCompilationInputs inputs = EvidenceFactory.InputsOf(EvidenceFactory.Param("LangVersion", spec));

        Assert.Equal(expected, inputs.ParseOptions.SpecifiedLanguageVersion);
    }

    [Fact]
    public void LangVersion_Absent_IsDefault()
        => Assert.Equal(LanguageVersion.Default, EvidenceFactory.InputsOf().ParseOptions.SpecifiedLanguageVersion);

    [Fact]
    public void DefineConstants_SplitOnSemicolonCommaAndSpace_WithDuplicatesDropped()
    {
        CscCompilationInputs inputs = EvidenceFactory.InputsOf(EvidenceFactory.Param("DefineConstants", "A;B,C D", "A"));

        Assert.Equal(["A", "B", "C", "D"], inputs.ParseOptions.PreprocessorSymbolNames, StringComparer.Ordinal);
    }

    [Fact]
    public void Features_LastValueWinsForADuplicateKey_AndNothingThrows()
    {
        CscCompilationInputs inputs = EvidenceFactory.InputsOf(EvidenceFactory.Param("Features", "a=1;b", "a=2", "A=3"));

        Assert.Equal("3", inputs.ParseOptions.Features["a"]);
        Assert.Equal("true", inputs.ParseOptions.Features["b"]);
        Assert.Equal(2, inputs.ParseOptions.Features.Count);
    }

    [Theory]
    [InlineData("exe", OutputKind.ConsoleApplication)]
    [InlineData("EXE", OutputKind.ConsoleApplication)]
    [InlineData("winexe", OutputKind.WindowsApplication)]
    [InlineData("module", OutputKind.NetModule)]
    [InlineData("appcontainerexe", OutputKind.WindowsRuntimeApplication)]
    [InlineData("winmdobj", OutputKind.WindowsRuntimeMetadata)]
    [InlineData("library", OutputKind.DynamicallyLinkedLibrary)]
    [InlineData("garbage", OutputKind.DynamicallyLinkedLibrary)]
    public void TargetType_IsMapped(string spec, OutputKind expected)
    {
        CscCompilationInputs inputs = EvidenceFactory.InputsOf(EvidenceFactory.Param("TargetType", spec));

        Assert.Equal(expected, inputs.CompilationOptions.OutputKind);
    }

    [Theory]
    [InlineData("enable", NullableContextOptions.Enable)]
    [InlineData("Disable", NullableContextOptions.Disable)]
    [InlineData("warnings", NullableContextOptions.Warnings)]
    [InlineData("annotations", NullableContextOptions.Annotations)]
    [InlineData("garbage", NullableContextOptions.Disable)]
    public void Nullable_IsMapped(string spec, NullableContextOptions expected)
    {
        CscCompilationInputs inputs = EvidenceFactory.InputsOf(EvidenceFactory.Param("Nullable", spec));

        Assert.Equal(expected, inputs.CompilationOptions.NullableContextOptions);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("True", true)]
    [InlineData("false", false)]
    [InlineData("garbage", false)]
    public void Booleans_AreParsed_AndGarbageIsFalse(string spec, bool expected)
    {
        CscCompilationInputs inputs = EvidenceFactory.InputsOf(
            EvidenceFactory.Param("AllowUnsafeBlocks", spec),
            EvidenceFactory.Param("CheckForOverflowUnderflow", spec));

        Assert.Equal(expected, inputs.CompilationOptions.AllowUnsafe);
        Assert.Equal(expected, inputs.CompilationOptions.CheckOverflow);
    }

    [Fact]
    public void Booleans_Absent_AreFalse()
    {
        CscCompilationInputs inputs = EvidenceFactory.InputsOf();

        Assert.False(inputs.CompilationOptions.AllowUnsafe);
        Assert.False(inputs.CompilationOptions.CheckOverflow);
    }

    [Fact]
    public void EvidenceCompilation_CarriesPathsParseOptionsAssemblyNameAndOptions()
    {
        CscCompilationInputs inputs = EvidenceFactory.InputsOf(
            EvidenceFactory.Param("OutputAssembly", "obj/Foo.dll"),
            EvidenceFactory.Param("LangVersion", "12.0"),
            EvidenceFactory.Param("DefineConstants", "DEBUG"),
            EvidenceFactory.Param("TargetType", "exe"),
            EvidenceFactory.Param("Nullable", "enable"));
        List<(string Path, SourceText Text)> sources =
        [
            ("/work/App/A.cs", SourceText.From("class A { }")),
            ("/work/App/B.cs", SourceText.From("class B { }")),
        ];

        CSharpCompilation compilation = EvidenceCompilation.Create(inputs, sources, [], TestContext.Current.CancellationToken);

        Assert.Equal("Foo", compilation.AssemblyName);
        Assert.Equal(OutputKind.ConsoleApplication, compilation.Options.OutputKind);
        Assert.Equal(NullableContextOptions.Enable, compilation.Options.NullableContextOptions);
        Assert.Equal(["/work/App/A.cs", "/work/App/B.cs"], compilation.SyntaxTrees.Select(static t => t.FilePath), StringComparer.Ordinal);
        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            CSharpParseOptions options = Assert.IsType<CSharpParseOptions>(tree.Options);
            Assert.Equal(LanguageVersion.CSharp12, options.SpecifiedLanguageVersion);
            Assert.Equal(["DEBUG"], options.PreprocessorSymbolNames, StringComparer.Ordinal);
        }
    }
}
