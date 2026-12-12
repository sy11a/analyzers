using System.Text.RegularExpressions;
using Sy11a.Metrics;
using Xunit;

namespace Sy11a.Analyzers.SmallTests;

/// <summary>
/// The R-038 file-name check of an EF migration lives twice: in C# (<see cref="EfMigrationFileName"/>, in Sy11a.Metrics, shared by the
/// Policy analyzer and the lint) and as an MSBuild inline task in this repository's Directory.Build.targets (the package's
/// targets carried it until #1368), which cannot reference an assembly (#645). This test compiles the inline task's copy out of the targets file and holds it to the C# one on
/// every name of a corpus, and to the documented regular expression, so neither can drift alone.
/// </summary>
public sealed partial class EfMigrationFileNameTargetsParityTests
{
    private static readonly string[] _corpus =
    [
        "20240101120000_InitialCreate.cs",
        "20240101120000_InitialCreate.Designer.cs",
        "20240101120000_A.cs",
        "20240101120000__x.cs",
        "20240101120000_Add_Table2.cs",
        "20240101120000_Add-Table.cs",
        "20240101120000_Add-Table.Designer.cs",
        "20240101120000_InitialCreate.txt",
        "99999999999999_Nines.cs",
        "00000000000000_Zeros.Designer.cs",
        "20240101120000_InitialCreate.Designer.g.cs",
        string.Empty,
        ".cs",
        "20240101120000_.cs",
        "20240101120000_.Designer.cs",
        "2024_A.cs",
        "x0240101120000_Name.cs",
        "2024010112000x_Name.cs",
        "202401011200000_Name.cs",
        "20240101120000-Name.cs",
        "20240101120000_1Name.cs",
        "20240101120000_-Name.cs",
        "20240101120000_Add.Table.cs",
        "20240101120000_Add Table.cs",
        "20240101120000_Add+Table.cs",
        "20240101120000_Ünï.cs",
        "٢٠٢٤٠١٠١١٢٠٠٠٠_Name.cs",
        "AppDbContextModelSnapshot.cs",
        "_Ctx2ModelSnapshot.cs",
        "ModelSnapshot.cs",
        "1AppModelSnapshot.cs",
        "App-DbModelSnapshot.cs",
        "App.DbModelSnapshot.cs",
        "ÄppModelSnapshot.cs",
        "AppModelSnapshot.Designer.cs",
        "Program.cs",
    ];

    [Fact]
    public void InlineTaskCopy_AgreesWithTheSharedCSharpCheck_OnEveryName()
    {
        Func<string, bool> inlineTask = InlineTaskCopy.Load(TestContext.Current.CancellationToken);

        foreach (string name in _corpus)
        {
            Assert.True(
                EfMigrationFileName.IsMatch(name) == inlineTask(name),
                $"the targets' inline task and EfMigrationFileName disagree on '{name}'");
        }
    }

    [Fact]
    public void BothCopies_AgreeWithTheDocumentedRegularExpression_OnEveryName()
    {
        Func<string, bool> inlineTask = InlineTaskCopy.Load(TestContext.Current.CancellationToken);

        foreach (string name in _corpus)
        {
            bool expected = DocumentedPattern.IsMatch(name);
            Assert.True(EfMigrationFileName.IsMatch(name) == expected, $"EfMigrationFileName disagrees with the pattern on '{name}'");
            Assert.True(inlineTask(name) == expected, $"the inline task disagrees with the pattern on '{name}'");
        }
    }

    // The R-038 patterns, ASCII only: the timestamped migration and its designer file, and the model snapshot.
    [GeneratedRegex(@"^(\d{14}_[A-Za-z_][A-Za-z0-9_-]*(\.Designer)?|[A-Za-z_][A-Za-z0-9_]*ModelSnapshot)\.cs$", RegexOptions.CultureInvariant | RegexOptions.ECMAScript, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DocumentedPattern { get; }
}
