using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Sy11a.Analyzers.Policy;
using Xunit;

namespace Sy11a.Analyzers.SmallTests;

/// <summary>
/// SYG0001 (R-038) runs in process on a compilation with stand-ins for the EF Core types: which files of an EF migration name
/// it judges (the tree's <c>generated_code</c> option the package's targets write) and what it accepts in them.
/// </summary>
public sealed class GeneratedLookingCodeAnalyzerTests
{
    private const string MigrationPath = "/repo/Migrations/20261011120000_AddOrders.cs";
    private const string DesignerPath = "/repo/Migrations/20261011120000_AddOrders.Designer.cs";
    private const string SnapshotPath = "/repo/Migrations/AppDbContextModelSnapshot.cs";

    private const string EfStubs = """
        using System;
        namespace Microsoft.EntityFrameworkCore
        {
            public class DbContext { }
            public sealed class ModelBuilder { }
        }
        namespace Microsoft.EntityFrameworkCore.Migrations
        {
            public sealed class MigrationBuilder { public void Sql(string sql) { } }
            public abstract class Migration
            {
                protected virtual void Up(MigrationBuilder migrationBuilder) { }
                protected virtual void Up(ModelBuilder modelBuilder) { }
                protected virtual void Down(MigrationBuilder migrationBuilder) { }
                protected virtual void BuildTargetModel(ModelBuilder modelBuilder) { }
            }
            [AttributeUsage(AttributeTargets.Class)]
            public sealed class MigrationAttribute : Attribute { public MigrationAttribute(string id) { } }
        }
        namespace Microsoft.EntityFrameworkCore.Infrastructure
        {
            public abstract class ModelSnapshot { protected abstract void BuildModel(ModelBuilder modelBuilder); }
            [AttributeUsage(AttributeTargets.Class)]
            public sealed class DbContextAttribute : Attribute { public DbContextAttribute(Type contextType) { } }
        }
        namespace App
        {
            public class AppDbContext : Microsoft.EntityFrameworkCore.DbContext { }
        }
        """;

    private const string MigrationAttribute = "[Migration(\"20261011120000_AddOrders\")]";

    private const string UpDown = """
            protected override void Up(MigrationBuilder migrationBuilder)
            {
                migrationBuilder.Sql("CREATE TABLE Orders (Id int)");
            }

            protected override void Down(MigrationBuilder migrationBuilder)
            {
                migrationBuilder.Sql("DROP TABLE Orders");
            }
        """;

    private static readonly IReadOnlyList<MetadataReference> _references = TestGateAnalyzerHarness.PlatformReferences;

    private sealed record Source(string Path, string Text, string? GeneratedCode = "true");

    private sealed record Report(string File, string Id, int Line, string Message);

    // A migration class; the attribute is on this half unless the test puts it on the Designer half.
    private static string MigrationClass(string body, string attribute = MigrationAttribute, string after = "")
    {
        return "using Microsoft.EntityFrameworkCore.Migrations;\n"
            + "namespace App;\n"
            + attribute + "\n"
            + "public partial class AddOrders : Migration\n"
            + "{\n"
            + body + "\n"
            + "}\n"
            + after;
    }

    private const string DesignerHalf = """
        using Microsoft.EntityFrameworkCore;
        using Microsoft.EntityFrameworkCore.Infrastructure;
        using Microsoft.EntityFrameworkCore.Migrations;
        namespace App;
        [DbContext(typeof(AppDbContext))]
        [Migration("20261011120000_AddOrders")]
        partial class AddOrders
        {
            protected override void BuildTargetModel(ModelBuilder modelBuilder)
            {
            }
        }
        """;

    private const string Snapshot = """
        using Microsoft.EntityFrameworkCore;
        using Microsoft.EntityFrameworkCore.Infrastructure;
        namespace App;
        [DbContext(typeof(AppDbContext))]
        partial class AppDbContextModelSnapshot : ModelSnapshot
        {
            protected override void BuildModel(ModelBuilder modelBuilder)
            {
            }
        }
        """;

    private static CSharpCompilation Compile(Source[] sources, bool withEfTypes, bool allowCompilerErrors)
    {
        List<SyntaxTree> trees = [.. sources.Select(s => CSharpSyntaxTree.ParseText(s.Text, path: s.Path, cancellationToken: TestContext.Current.CancellationToken))];
        if (withEfTypes)
        {
            trees.Add(CSharpSyntaxTree.ParseText(EfStubs, path: "/repo/EfStubs.cs", cancellationToken: TestContext.Current.CancellationToken));
        }

        CSharpCompilation compilation = CSharpCompilation.Create(
            "Tests",
            trees,
            _references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        if (!allowCompilerErrors)
        {
            Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity is DiagnosticSeverity.Error));
        }

        return compilation;
    }

    private static async Task<Report[]> AnalyzeAsync(Source[] sources, bool withEfTypes = true, bool allowCompilerErrors = false)
    {
        CompilationWithAnalyzers withAnalyzers = Compile(sources, withEfTypes, allowCompilerErrors).WithAnalyzers(
            [new GeneratedLookingCodeAnalyzer()],
            new AnalyzerOptions([], new TreeOptionsProvider(sources.ToDictionary(s => s.Path, s => s.GeneratedCode, StringComparer.Ordinal))));
        ImmutableArray<Diagnostic> diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

        return
        [
            .. diagnostics
                .Select(d => new Report(
                    d.Location.SourceTree!.FilePath,
                    d.Id,
                    d.Location.GetLineSpan().StartLinePosition.Line + 1,
                    d.GetMessage(CultureInfo.InvariantCulture)))
                .OrderBy(r => r.File, StringComparer.Ordinal)
                .ThenBy(r => r.Line),
        ];
    }

    // The 1-based line of the first line holding the needle.
    private static int LineOf(string text, string needle)
    {
        string[] lines = text.Split('\n');
        return Array.FindIndex(lines, l => l.Contains(needle, StringComparison.Ordinal)) + 1;
    }

    private static void AssertReported(Report report, string path, int line)
    {
        Assert.Equal("SYG0001", report.Id);
        Assert.Equal(path, report.File);
        Assert.Equal(line, report.Line);
    }

    // ---- not reported ----

    [Fact]
    public async Task RealMigrationPair_ReportsNothingAsync()
    {
        Assert.Empty(await AnalyzeAsync(
            [
                new Source(MigrationPath, MigrationClass(UpDown, attribute: string.Empty)),
                new Source(DesignerPath, DesignerHalf),
            ]));
    }

    [Fact]
    public async Task DashedMigrationPair_ReportsNothingAsync()
    {
        Assert.Empty(await AnalyzeAsync(
            [
                new Source("/repo/Migrations/20260701104604_Phase5b-ModelEvaluationRecord.cs", MigrationClass(UpDown, attribute: string.Empty)),
                new Source("/repo/Migrations/20260701104604_Phase5b-ModelEvaluationRecord.Designer.cs", DesignerHalf),
            ]));
    }

    [Fact]
    public async Task DashAsTheFirstNameCharacter_IsNotAMigrationNameAsync() =>
        Assert.Empty(await AnalyzeAsync([new Source("/repo/Migrations/20260701104604_-Bad.cs", "internal static class OrderHelpers { }\n")]));

    [Fact]
    public async Task DashedMigrationFileNameWithANonMigrationType_IsReportedAsync()
    {
        const string path = "/repo/Migrations/20260701104604_Phase5b-ModelEvaluationRecord.cs";
        string text = MigrationClass(UpDown, after: "internal static class OrderHelpers { }\n");

        Report report = Assert.Single(await AnalyzeAsync([new Source(path, text)]));

        AssertReported(report, path, LineOf(text, "class OrderHelpers"));
    }

    [Fact]
    public async Task ModelSnapshot_ReportsNothingAsync() => Assert.Empty(await AnalyzeAsync([new Source(SnapshotPath, Snapshot)]));

    [Fact]
    public async Task HandEditedUpBody_ReportsNothingAsync()
    {
        const string body = """
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    int rows = 3;
                    for (int i = 0; i < rows; i++)
                    {
                        migrationBuilder.Sql("UPDATE Orders SET Id = Id + " + i);
                    }
                }
            """;

        Assert.Empty(await AnalyzeAsync([new Source(MigrationPath, MigrationClass(body))]));
    }

    [Fact]
    public async Task NonMigrationNamedFileWithAnyCode_ReportsNothingAsync()
    {
        const string text = """
            public enum Kind { A }
            public delegate void Done();
            internal static class OrderHelpers { private static int _x; public static void Run() { } }
            """;

        Assert.Empty(await AnalyzeAsync([new Source("/repo/Orders.cs", text)]));
        Assert.Empty(await AnalyzeAsync([new Source("/repo/Migrations/2026101112000_AddOrders.cs", text)]));
        Assert.Empty(await AnalyzeAsync([new Source("/repo/Migrations/20261011120000_-Add.cs", text)]));
        Assert.Empty(await AnalyzeAsync([new Source("/repo/Migrations/20261011120000_AddOrders.Designer.g.cs", text)]));
        Assert.Empty(await AnalyzeAsync([new Source("/repo/Migrations/ModelSnapshot.cs", text)]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    [InlineData("auto")]
    [InlineData("")]
    public async Task MigrationNamedFileWhoseGeneratedCodeIsNotTrue_ReportsNothingAsync(string? generatedCode)
    {
        string text = MigrationClass(UpDown, after: "internal static class OrderHelpers { }\n");

        Assert.Empty(await AnalyzeAsync([new Source(MigrationPath, text, generatedCode)]));
    }

    [Fact]
    public async Task GeneratedCodeValue_IsComparedWithoutCaseAsync()
    {
        string text = MigrationClass(UpDown, after: "internal static class OrderHelpers { }\n");

        _ = Assert.Single(await AnalyzeAsync([new Source(MigrationPath, text, "TRUE")]));
    }

    // ---- reported ----

    [Fact]
    public async Task ExtraClassInAMigrationFile_IsReportedAtItsNameAsync()
    {
        string text = MigrationClass(UpDown, after: "internal static class OrderHelpers { }\n");

        Report report = Assert.Single(await AnalyzeAsync([new Source(MigrationPath, text)]));

        AssertReported(report, MigrationPath, LineOf(text, "class OrderHelpers"));
        Assert.Contains("'App.OrderHelpers' is not an EF Core migration or model snapshot", report.Message, StringComparison.Ordinal);
        Assert.Contains(MigrationPath, report.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExtraClassInASnapshotFile_IsReportedAsync()
    {
        const string text = Snapshot + "\ninternal static class SnapshotHelpers { }\n";

        AssertReported(Assert.Single(await AnalyzeAsync([new Source(SnapshotPath, text)])), SnapshotPath, LineOf(text, "class SnapshotHelpers"));
    }

    [Fact]
    public async Task ExtraClassInADesignerFile_IsReportedAsync()
    {
        const string text = DesignerHalf + "\ninternal class Evil { }\n";

        Report report = Assert.Single(await AnalyzeAsync(
            [new Source(MigrationPath, MigrationClass(UpDown, attribute: string.Empty)), new Source(DesignerPath, text)]));

        AssertReported(report, DesignerPath, LineOf(text, "class Evil"));
    }

    [Fact]
    public async Task Enum_IsReportedAsync()
    {
        string text = MigrationClass(UpDown, after: "public enum Kind { A }\n");

        Report report = Assert.Single(await AnalyzeAsync([new Source(MigrationPath, text)]));

        AssertReported(report, MigrationPath, LineOf(text, "enum Kind"));
        Assert.Contains("'App.Kind'", report.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delegate_IsReportedAsync()
    {
        string text = MigrationClass(UpDown, after: "public delegate void Done();\n");

        Report report = Assert.Single(await AnalyzeAsync([new Source(MigrationPath, text)]));

        AssertReported(report, MigrationPath, LineOf(text, "delegate void Done"));
        Assert.Contains("'App.Done'", report.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Struct_AndInterface_AndRecord_AreReportedAsync()
    {
        string text = MigrationClass(UpDown, after: "public struct S { }\npublic interface I { }\npublic record R(int A);\n");

        Report[] reports = await AnalyzeAsync([new Source(MigrationPath, text)]);

        Assert.Equal(
            [LineOf(text, "struct S"), LineOf(text, "interface I"), LineOf(text, "record R")],
            [.. reports.Select(r => r.Line)]);
        Assert.All(reports, r => Assert.Equal("SYG0001", r.Id));
    }

    [Fact]
    public async Task TopLevelStatement_IsReportedOnItsOwnAsync()
    {
        const string text = "System.Console.WriteLine(\"hello\");\nSystem.Console.WriteLine(\"again\");\n";

        Report[] reports = await AnalyzeAsync([new Source(MigrationPath, text)], allowCompilerErrors: true);

        Assert.Equal(2, reports.Length);
        AssertReported(reports[0], MigrationPath, 1);
        AssertReported(reports[1], MigrationPath, 2);
        Assert.All(reports, r => Assert.Contains("top-level statement", r.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task NestedTypeInAMigration_IsReportedAsync()
    {
        const string body = UpDown + "\n    private sealed class Helper { }\n    private enum Mode { A }\n";
        string text = MigrationClass(body);

        Report[] reports = await AnalyzeAsync([new Source(MigrationPath, text)]);

        Assert.Equal([LineOf(text, "class Helper"), LineOf(text, "enum Mode")], [.. reports.Select(r => r.Line)]);
        Assert.All(reports, r => Assert.Equal("SYG0001", r.Id));
        Assert.Contains("'App.AddOrders.Helper'", reports[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HelperMethodInAMigration_IsReportedAtTheMemberAsync()
    {
        string text = MigrationClass(UpDown + "\n    private static int Twice(int x) => x * 2;");

        Report report = Assert.Single(await AnalyzeAsync([new Source(MigrationPath, text)]));

        AssertReported(report, MigrationPath, LineOf(text, "Twice"));
        Assert.Contains("'App.AddOrders' declares member 'Twice'", report.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FieldInAMigration_IsReportedAtItsFirstTokenAsync()
    {
        string text = MigrationClass(UpDown + "\n    private readonly int _count = 1;");

        Report report = Assert.Single(await AnalyzeAsync([new Source(MigrationPath, text)]));

        AssertReported(report, MigrationPath, LineOf(text, "_count"));
        Assert.Contains("declares member 'private'", report.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConstructorInAMigration_IsReportedAsync()
    {
        string text = MigrationClass(UpDown + "\n    public AddOrders() { }");

        Report report = Assert.Single(await AnalyzeAsync([new Source(MigrationPath, text)]));

        AssertReported(report, MigrationPath, LineOf(text, "public AddOrders()"));
        Assert.Contains("declares member 'AddOrders'", report.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PropertyInAMigration_IsReportedAsync()
    {
        string text = MigrationClass(UpDown + "\n    public int Count { get; set; }");

        AssertReported(Assert.Single(await AnalyzeAsync([new Source(MigrationPath, text)])), MigrationPath, LineOf(text, "Count"));
    }

    [Fact]
    public async Task UpWithoutOverride_IsReportedAsync()
    {
        const string body = "    protected void Up(MigrationBuilder migrationBuilder) { }";
        string text = MigrationClass(body);

        AssertReported(Assert.Single(await AnalyzeAsync([new Source(MigrationPath, text)])), MigrationPath, LineOf(text, "void Up"));
    }

    [Fact]
    public async Task UpWithAnotherParameterType_IsReportedAsync()
    {
        const string body = "    protected override void Up(Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder) { }";
        string text = MigrationClass(body);

        AssertReported(Assert.Single(await AnalyzeAsync([new Source(MigrationPath, text)])), MigrationPath, LineOf(text, "void Up"));
    }

    [Fact]
    public async Task BuildTargetModelWithAMigrationBuilder_IsReportedAsync()
    {
        string text = DesignerHalf.Replace("BuildTargetModel(ModelBuilder modelBuilder)", "BuildTargetModel(MigrationBuilder modelBuilder)", StringComparison.Ordinal)
            .Replace("protected override void BuildTargetModel", "protected void BuildTargetModel", StringComparison.Ordinal);

        Report report = Assert.Single(await AnalyzeAsync(
            [new Source(MigrationPath, MigrationClass(UpDown, attribute: string.Empty)), new Source(DesignerPath, text)]));

        AssertReported(report, DesignerPath, LineOf(text, "BuildTargetModel"));
    }

    [Fact]
    public async Task MigrationNameOnASnapshotOverride_IsReportedAsync()
    {
        // A snapshot may only override BuildModel; Up is a migration member.
        string text = Snapshot.Replace("BuildModel", "Up", StringComparison.Ordinal);

        AssertReported(
            Assert.Single(await AnalyzeAsync([new Source(SnapshotPath, text)], allowCompilerErrors: true)),
            SnapshotPath,
            LineOf(text, "void Up"));
    }

    [Fact]
    public async Task ClassDerivingFromMigrationWithoutTheMigrationAttribute_IsReportedAsync()
    {
        string text = MigrationClass(UpDown, attribute: string.Empty);

        Report report = Assert.Single(await AnalyzeAsync([new Source(MigrationPath, text)]));

        AssertReported(report, MigrationPath, LineOf(text, "class AddOrders"));
        Assert.Contains("'App.AddOrders' is not an EF Core migration or model snapshot", report.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SnapshotWithoutTheDbContextAttribute_IsReportedAsync()
    {
        string text = Snapshot.Replace("[DbContext(typeof(AppDbContext))]", string.Empty, StringComparison.Ordinal);

        AssertReported(Assert.Single(await AnalyzeAsync([new Source(SnapshotPath, text)])), SnapshotPath, LineOf(text, "class AppDbContextModelSnapshot"));
    }

    [Fact]
    public async Task EveryTypeIsReported_WhenTheEfTypesAreAbsentFromTheCompilationAsync()
    {
        string migration = MigrationClass(UpDown);

        Report[] reports = await AnalyzeAsync(
            [new Source(MigrationPath, migration), new Source(SnapshotPath, Snapshot)],
            withEfTypes: false,
            allowCompilerErrors: true);

        Assert.Equal(2, reports.Length);
        AssertReported(reports[0], MigrationPath, LineOf(migration, "class AddOrders"));
        AssertReported(reports[1], SnapshotPath, LineOf(Snapshot, "class AppDbContextModelSnapshot"));
    }

    [Fact]
    public async Task SeveralViolationsInOneFile_AreEachReportedAsync()
    {
        string text = MigrationClass(
            UpDown + "\n    private int _x;\n    private void Helper() { }",
            after: "internal class Extra { }\npublic enum Kind { A }\n");

        Report[] reports = await AnalyzeAsync([new Source(MigrationPath, text)]);

        Assert.Equal(
            [LineOf(text, "_x"), LineOf(text, "Helper"), LineOf(text, "class Extra"), LineOf(text, "enum Kind")],
            [.. reports.Select(r => r.Line)]);
    }

    private sealed class TreeOptionsProvider(Dictionary<string, string?> generatedCode) : AnalyzerConfigOptionsProvider
    {
        private static readonly FixedOptions _none = new([with(StringComparer.Ordinal)]);

        public override AnalyzerConfigOptions GlobalOptions => _none;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree)
        {
            return generatedCode.TryGetValue(tree.FilePath, out string? value) && value is not null
                ? new FixedOptions(new Dictionary<string, string>(StringComparer.Ordinal) { ["generated_code"] = value })
                : _none;
        }

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => _none;
    }

    private sealed class FixedOptions(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);
    }
}
