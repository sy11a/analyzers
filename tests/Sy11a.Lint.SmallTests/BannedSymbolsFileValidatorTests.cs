using System.Text;
using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The workspace BannedSymbols.txt check (0006 step 7, R-070): UTF-8, blank and <c>//</c> lines skipped, every other line
/// <c>&lt;doc id&gt;;&lt;message&gt;</c>; the first bad line is named.
/// </summary>
public sealed class BannedSymbolsFileValidatorTests
{
    private const string Rule = "M:System.Console.WriteLine(System.String);use the logger";

    private static readonly byte[] _bom = [0xEF, 0xBB, 0xBF];

    private static (bool Valid, BannedSymbolsFileValidator.Problem? Problem) Validate(byte[] bytes)
    {
        bool valid = BannedSymbolsFileValidator.TryValidate(bytes, out BannedSymbolsFileValidator.Problem? problem);
        return (valid, problem);
    }

    private static (bool Valid, BannedSymbolsFileValidator.Problem? Problem) Validate(string text) =>
        Validate(Encoding.UTF8.GetBytes(text));

    private static void AssertValid(byte[] bytes)
    {
        (bool valid, BannedSymbolsFileValidator.Problem? problem) = Validate(bytes);
        Assert.True(valid);
        Assert.Null(problem);
    }

    private static void AssertBadLine(string text, int line, string reasonPart)
    {
        (bool valid, BannedSymbolsFileValidator.Problem? problem) = Validate(text);
        Assert.False(valid);
        Assert.True(problem is not null);
        Assert.Equal(line, problem.Value.LineNumber);
        Assert.Contains(reasonPart, problem.Value.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void AValidFile_PassesWithEveryLineTerminator(string eol)
    {
        string text = string.Join(eol, "// house rules", Rule, string.Empty, "T:System.Threading.Thread;do not use threads", "   ", "N:System.Reflection;no reflection") + eol;

        AssertValid(Encoding.UTF8.GetBytes(text));
    }

    [Fact]
    public void AValidFile_PassesWithoutATrailingNewline() => AssertValid(Encoding.UTF8.GetBytes(Rule));

    [Fact]
    public void AValidFile_PassesWithAByteOrderMark() => AssertValid([.. _bom, .. Encoding.UTF8.GetBytes(Rule + "\n")]);

    [Fact]
    public void AnEmptyFile_AndACommentOnlyFile_Pass()
    {
        AssertValid([]);
        AssertValid(Encoding.UTF8.GetBytes("// nothing banned yet\n\n"));
    }

    [Theory]
    [InlineData("T:A")]
    [InlineData("M:A.B")]
    [InlineData("F:A.b")]
    [InlineData("P:A.B")]
    [InlineData("E:A.B")]
    [InlineData("N:A")]
    public void EverySupportedPrefix_Passes(string id) => AssertValid(Encoding.UTF8.GetBytes(id + ";say why\n"));

    [Fact]
    public void ASemicolonInsideTheMessage_IsPartOfTheMessage() =>
        AssertValid(Encoding.UTF8.GetBytes("M:A.B;use C; or D; never E\n"));

    [Fact]
    public void ANonAsciiMessage_Passes() =>
        AssertValid(Encoding.UTF8.GetBytes("M:A.B;не использовать — используйте логгер\n"));

    [Fact]
    public void ALineWithoutASemicolon_IsRejectedWithItsLineNumber() =>
        AssertBadLine("// c\n" + Rule + "\nM:A.B\n", line: 3, "no message");

    [Theory]
    [InlineData("M:A.B;")]
    [InlineData("M:A.B;   ")]
    [InlineData("M:A.B;\t")]
    public void AnEmptyMessage_IsRejected(string line) =>
        AssertBadLine(Rule + "\n" + line + "\n", line: 2, "no message");

    [Theory]
    [InlineData("A.B;use C")]
    [InlineData("X:A.B;use C")]
    [InlineData("m:A.B;use C")]
    [InlineData(";use C")]
    [InlineData("Method:A.B;use C")]
    public void ABadOrMissingPrefix_IsRejected(string line) =>
        AssertBadLine(line + "\n", line: 1, "documentation comment ID");

    [Theory]
    [InlineData("M:;use C")]
    [InlineData("T: ;use C")]
    [InlineData("N:;use C")]
    public void ABarePrefix_IsRejected(string line) =>
        AssertBadLine("// c\n\n" + line + "\n", line: 3, "documentation comment ID");

    [Fact]
    public void OnlyTheFirstBadLine_IsReported() =>
        AssertBadLine(Rule + "\nbad one\nbad two\n", line: 2, "no message");

    [Fact]
    public void ALineNumberCountsCrLfAndBlankLines() =>
        AssertBadLine("// a\r\n\r\n" + Rule + "\r\nnope\r\n", line: 4, "no message");

    [Fact]
    public void ALineNumberAfterABom_StartsAtOne() =>
        Assert.Equal(1, BadLineOf([.. _bom, .. Encoding.UTF8.GetBytes("nope\n")]));

    [Fact]
    public void InvalidUtf8_NamesTheLineOfTheFirstInvalidByte()
    {
        byte[] bytes = [.. Encoding.UTF8.GetBytes(Rule + "\n// ok\n// bad "), 0xFF, 0xFE, .. Encoding.UTF8.GetBytes("\n// later\n")];

        (bool valid, BannedSymbolsFileValidator.Problem? problem) = Validate(bytes);

        Assert.False(valid);
        Assert.Equal(3, problem!.Value.LineNumber);
        Assert.Contains("UTF-8", problem.Value.Reason, StringComparison.Ordinal);
    }

    private static readonly Dictionary<string, (byte[] Bytes, int ExpectedLine)> _invalidUtf8Cases = new(StringComparer.Ordinal)
    {
        ["wins over a later bad line"] = ([.. Encoding.UTF8.GetBytes(Rule + "\n"), 0xC3, 0x28, .. Encoding.UTF8.GetBytes("\nnope\n")], 2),
        ["a truncated multi-byte sequence at the end"] = ([.. Encoding.UTF8.GetBytes(Rule + "\n"), 0xD0], 2),
        ["after a BOM"] = ([.. _bom, .. Encoding.UTF8.GetBytes("// a\n"), 0x80], 2),
        ["in a CR-only file, the line of the first invalid byte"] = ([.. Encoding.UTF8.GetBytes(Rule + "\r// ok\r// bad "), 0xFF, .. Encoding.UTF8.GetBytes("\r// later\r")], 3),
        ["after mixed line endings, each break counts once"] = ([.. Encoding.UTF8.GetBytes(Rule + "\r\n// a\r// b\n// c\r\n// bad "), 0xFF], 5),
        ["right after a CRLF pair, on the next line"] = ([.. Encoding.UTF8.GetBytes("// a\r\n"), 0xFF], 2),
        ["right after a bare CR, on the next line"] = ([.. Encoding.UTF8.GetBytes("// a\r"), 0xFF], 2),
    };

    public static TheoryData<string> InvalidUtf8CaseNames => [.. _invalidUtf8Cases.Keys];

    [Theory]
    [MemberData(nameof(InvalidUtf8CaseNames))]
    public void InvalidUtf8_NamesItsLine(string name)
    {
        (byte[] bytes, int expectedLine) = _invalidUtf8Cases[name];

        Assert.Equal(expectedLine, BadLineOf(bytes));
    }

    [Fact]
    public void ANullArray_Throws() =>
        _ = Assert.Throws<ArgumentNullException>(() => BannedSymbolsFileValidator.TryValidate(null!, out _));

    private static int BadLineOf(byte[] bytes)
    {
        (bool valid, BannedSymbolsFileValidator.Problem? problem) = Validate(bytes);
        Assert.False(valid);
        return problem!.Value.LineNumber;
    }
}
