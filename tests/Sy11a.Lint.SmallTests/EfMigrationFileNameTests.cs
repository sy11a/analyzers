using Sy11a.Metrics;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The R-038 file-name check of an EF Core migration (#644): a timestamped migration or its designer file keeps the
/// name given to `migrations add` verbatim, dashes included, and a model snapshot is an identifier plus the fixed suffix.
/// </summary>
public sealed class EfMigrationFileNameTests
{
    [Theory]
    // Plain suffix, identifier name.
    [InlineData("20240101120000_InitialCreate.cs", true)]
    // Designer suffix is matched before the plain one.
    [InlineData("20240101120000_InitialCreate.Designer.cs", true)]
    // Shortest accepted stem: timestamp, '_' and one identifier-start character.
    [InlineData("20240101120000_A.cs", true)]
    // '_' is an identifier-start character.
    [InlineData("20240101120000__x.cs", true)]
    // Digits and '_' are fine after the first name character.
    [InlineData("20240101120000_Add_Table2.cs", true)]
    // '-' later in the name keeps the file generated (#644).
    [InlineData("20240101120000_Add-Table.cs", true)]
    [InlineData("20240101120000_Add-Table.Designer.cs", true)]
    // Neither suffix: rejected before anything else is looked at.
    [InlineData("20240101120000_InitialCreate.txt", false)]
    [InlineData("", false)]
    // Stem one character too short (no name character after '_').
    [InlineData("20240101120000_.cs", false)]
    // Stem too short for a timestamp.
    [InlineData("2024_A.cs", false)]
    // Non-digit in the timestamp, first position.
    [InlineData("x0240101120000_Name.cs", false)]
    // Non-digit in the timestamp, last position.
    [InlineData("2024010112000x_Name.cs", false)]
    // Missing '_' after the timestamp.
    [InlineData("20240101120000-Name.cs", false)]
    // Digit as the first name character.
    [InlineData("20240101120000_1Name.cs", false)]
    // '-' as the first name character.
    [InlineData("20240101120000_-Name.cs", false)]
    // Later non-identifier characters.
    [InlineData("20240101120000_Add.Table.cs", false)]
    [InlineData("20240101120000_Add Table.cs", false)]
    [InlineData("20240101120000_Add+Table.cs", false)]
    // Model snapshot: identifier stem plus fixed suffix.
    [InlineData("AppDbContextModelSnapshot.cs", true)]
    [InlineData("_Ctx2ModelSnapshot.cs", true)]
    // Model snapshot with an empty stem.
    [InlineData("ModelSnapshot.cs", false)]
    // Model snapshot whose first character is a digit.
    [InlineData("1AppModelSnapshot.cs", false)]
    // Model snapshot with a bad character later in the stem (no '-' allowed here).
    [InlineData("App-DbModelSnapshot.cs", false)]
    [InlineData("App.DbModelSnapshot.cs", false)]
    // Ordinary source files are not migrations.
    [InlineData("Program.cs", false)]
    public void IsEfMigrationFileName_MatchesTheEfNamingShapes(string fileName, bool expected) =>
        Assert.Equal(expected, EfMigrationFileName.IsMatch(fileName));
}
