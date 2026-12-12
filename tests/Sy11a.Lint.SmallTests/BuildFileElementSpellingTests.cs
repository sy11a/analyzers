using System.Globalization;
using System.Reflection;
using System.Text;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The spellings of a build-file element MSBuild accepts and the text scan must read the way MSBuild does (#1246): two
/// elements of one name on one line, CDATA sections and comments in the text, a self-closing element split across lines,
/// and files of many elements, which must cost each element its own lines only.
/// </summary>
public sealed class BuildFileElementSpellingTests
{
    private const string File = "/repo/Directory.Build.props";
    private const string Run = "RunAnalyzers";

    // A props file whose property group holds the given lines (line 3 on).
    private static string[] PropsWith(params string[] lines) =>
        ["<Project>", "  <PropertyGroup>", .. lines, "  </PropertyGroup>", "</Project>"];

    // The cache serves the lines from a snapshot: no file is read.
    private static BypassFileCache CacheOf(string[] lines)
    {
        ConfigFileSnapshot snapshot = new();
        snapshot.Add(File, Encoding.UTF8.GetBytes(string.Join('\n', lines)));
        return new BypassFileCache("/repo", TrackedFiles.Unavailable, selfPolicy: false, snapshot);
    }

    // Every element of the name the index finds, with its line, its column and its text.
    private static List<(int Line, int Column, string? Text)> Elements(string[] lines, string name = Run)
    {
        BypassFileCache cache = CacheOf(lines);
        BuildFileIndex index = cache.GetBuildFileIndex(File);
        List<(int Line, int Column, string? Text)> elements = [];
        foreach ((int line, int column) in index.ElementOpens.GetValueOrDefault(name) ?? [])
        {
            elements.Add((line, column, BuildFileScanner.ExtractElementText(cache, File, line - 1, column, name)));
        }

        return elements;
    }

    private static int ColumnOf(string line, string text) => line.IndexOf(text, StringComparison.Ordinal) + 1;

    // ---- two or more elements of one name on one line: each is read at its own column ----

    // Fails on b52bbfad: BuildFileScanner.ExtractElementTextOnLine read the first element of the line only.
    [Fact]
    public void TwoElementsOnALine_TheWeakeningLastOne_IsReadAtItsColumn()
    {
        const string line = "    <RunAnalyzers>true</RunAnalyzers><RunAnalyzers>false</RunAnalyzers>";

        Assert.Equal([(3, 5, "true"), (3, ColumnOf(line, "<RunAnalyzers>false"), "false")], Elements(PropsWith(line)));
    }

    [Fact]
    public void TwoElementsOnALine_TheWeakeningFirstThenRestored_BothAreRead()
    {
        const string line = "    <RunAnalyzers>false</RunAnalyzers><RunAnalyzers>true</RunAnalyzers>";

        Assert.Equal([(3, 5, "false"), (3, ColumnOf(line, "<RunAnalyzers>true"), "true")], Elements(PropsWith(line)));
    }

    [Fact]
    public void ThreeElementsOnALine_WithAttributesAndACondition_EachIsRead()
    {
        const string line = "    <RunAnalyzers Label=\"a>b\">true</RunAnalyzers>"
            + "<RunAnalyzers Condition=\"'$(X)' == ''\">false</RunAnalyzers>"
            + "<RunAnalyzers  >true</RunAnalyzers>";

        Assert.Equal(
            [
                (3, 5, "true"),
                (3, ColumnOf(line, "<RunAnalyzers Condition"), "false"),
                (3, ColumnOf(line, "<RunAnalyzers  >"), "true"),
            ],
            Elements(PropsWith(line)));
    }

    // A longer name is another element, on the same line too.
    [Fact]
    public void ALongerNameOnTheLine_IsNotAnElementOfTheName()
    {
        const string line = "    <RunAnalyzersDuringBuild>true</RunAnalyzersDuringBuild><RunAnalyzers>false</RunAnalyzers>";

        Assert.Equal([(3, ColumnOf(line, "<RunAnalyzers>"), "false")], Elements(PropsWith(line)));
    }

    // ---- CDATA and comments: the value MSBuild reads ----

    // Fails on b52bbfad: the raw text "<![CDATA[false]]>" was compared.
    [Theory]
    [InlineData("<![CDATA[false]]>")]
    [InlineData("  <![CDATA[false]]>  ")]
    [InlineData("<![CDATA[fal]]><![CDATA[se]]>")]
    [InlineData("<![CDATA[</RunAnalyzers>]]>")]
    public void ACdataSection_IsUnwrapped(string text)
    {
        string expected = text.Contains("</", StringComparison.Ordinal) ? "</RunAnalyzers>" : "false";

        Assert.Equal([(3, 5, expected)], Elements(PropsWith($"    <RunAnalyzers>{text}</RunAnalyzers>")));
    }

    // Fails on b52bbfad: the text ended at the close tag inside the comment ("false<!--").
    [Fact]
    public void ACommentHoldingTheCloseTag_DoesNotEndTheText()
    {
        Assert.Equal(
            [(3, 5, "false")],
            Elements(PropsWith("    <RunAnalyzers>false<!-- </RunAnalyzers> --></RunAnalyzers>")));
    }

    // Fails on b52bbfad: the comment was part of the text.
    [Theory]
    [InlineData("<!-- off -->false")]
    [InlineData("false<!-- off -->")]
    [InlineData("fa<!-- - -->lse")]
    public void AComment_IsDropped(string text) =>
        Assert.Equal([(3, 5, "false")], Elements(PropsWith($"    <RunAnalyzers>{text}</RunAnalyzers>")));

    [Fact]
    public void ACommentOnly_IsAnEmptyValue() =>
        Assert.Equal([(3, 5, string.Empty)], Elements(PropsWith("    <RunAnalyzers><!-- false --></RunAnalyzers>")));

    // Fails on 6652258a: the CDATA section was unwrapped wherever it stood ("false"); MSBuild keeps the raw inner XML
    // when text comes before the CDATA section (measured with dotnet msbuild -getProperty).
    [Theory]
    [InlineData("fa<![CDATA[ls]]>e")]
    [InlineData("tr<![CDATA[u]]>e")]
    public void TextThenCdata_IsTheRawInnerXml(string text) =>
        Assert.Equal([(3, 5, text)], Elements(PropsWith($"    <RunAnalyzers>{text}</RunAnalyzers>")));

    // Fails on b52bbfad: the close tag inside the comment closed the element in the index (its depth went below zero)
    // and in the text reader.
    [Fact]
    public void ACommentOverTheLines_HoldingTheCloseTag_DoesNotEndTheText()
    {
        Assert.Equal(
            [(3, 5, "false\n    ")],
            Elements(PropsWith("    <RunAnalyzers><!--", "      </RunAnalyzers> -->false", "    </RunAnalyzers>")));
    }

    // Fails on b52bbfad: the close tag inside the CDATA section ended the text. The line break is a character of the
    // section.
    [Fact]
    public void ACdataSectionOverTheLines_IsUnwrapped()
    {
        Assert.Equal(
            [(3, 5, "fal\nse")],
            Elements(PropsWith("    <RunAnalyzers><![CDATA[fal", "se]]></RunAnalyzers>")));
    }

    // Fails on b52bbfad: the commented-out element was indexed as an element.
    [Fact]
    public void ACommentedOutElement_IsNotAnElement()
    {
        Assert.Empty(Elements(PropsWith(
            "    <!-- <RunAnalyzers>false</RunAnalyzers> -->",
            "    <!--",
            "    <RunAnalyzers>false</RunAnalyzers>",
            "    -->")));
    }

    // Pin: the plain spellings read as before, the padding kept (MSBuild does not trim: " false ", measured).
    [Theory]
    [InlineData("    <RunAnalyzers> false </RunAnalyzers>", " false ")]
    [InlineData("    <RunAnalyzers/>", "")]
    [InlineData("    <RunAnalyzers Condition=\"'$(A)' == 'b'\" />", "")]
    public void APlainElement_ReadsAsBefore(string line, string expected) =>
        Assert.Equal([(3, 5, expected)], Elements(PropsWith(line)));

    // ---- a self-closing element split across lines ----

    // Fails on b52bbfad: the index kept the split self-closing element open, so every later line counted as inside it.
    [Fact]
    public void ASelfClosingElementSplitAcrossLines_ClosesInTheIndex()
    {
        BuildFileIndex index = BuildFileIndexBuilder.Build(PropsWith(
            "    <RunAnalyzers",
            "      Condition=\"'$(A)' == 'b'\" />",
            "    <Other>x</Other>",
            "    <RunAnalyzers>",
            "      false",
            "    </RunAnalyzers>",
            "    <Other>y</Other>"));

        Assert.Equal([3, 6], index.ElementOpenLines[Run]);
        Assert.Equal([3, 4, 6, 7, 8], index.InsideLines[Run]);
    }

    [Fact]
    public void ASelfClosingElementSplitAcrossLines_HasNoText_AndTheWeakeningElementAfterItIsRead()
    {
        Assert.Equal(
            [(3, 5, string.Empty), (5, 5, "false")],
            Elements(PropsWith(
                "    <RunAnalyzers",
                "      Condition=\"'$(A)' == '/>'\" />",
                "    <RunAnalyzers",
                "      >false</RunAnalyzers>")));
    }

    // Pin: a '<' inside an open tag that has not ended breaks the tag, and the element that opens there is indexed.
    [Fact]
    public void OpenTagsThatNeverEnd_AreEachIndexed()
    {
        BuildFileIndex index = BuildFileIndexBuilder.Build(
            ["<Project>", "  <PropertyGroup>", "    <RunAnalyzers", "    <RunAnalyzers", "    <RunAnalyzers"]);

        Assert.Equal([3, 4, 5], index.ElementOpenLines[Run]);
    }

    // Fails on b52bbfad: the close tag inside the comment counted, the depth went below zero and the next element's
    // text line was not an inside line.
    [Fact]
    public void ACloseTagInAComment_DoesNotCloseInTheIndex()
    {
        BuildFileIndex index = BuildFileIndexBuilder.Build(PropsWith(
            "    <RunAnalyzers>true<!-- </RunAnalyzers> --></RunAnalyzers>",
            "    <RunAnalyzers>",
            "      false",
            "    </RunAnalyzers>"));

        Assert.Equal([3, 4, 5, 6], index.InsideLines[Run]);
        Assert.Equal([(3, 5), (4, 5)], index.ElementOpens[Run]);
    }

    // ---- many elements: each costs its own lines ----

    // Linear in the number of lines: before the fix every open read every line after it (O(N^2)); there is no
    // read-count seam, so the row pins the result on a large N. Each unclosed element stops at the next open tag of its
    // name with an unknown value (null: the caller anchors it), never with the text before that tag.
    [Fact]
    public void ManyUnclosedElements_EachStopsUnknownAtTheNext_AndTheLastWeakeningOneIsRead()
    {
        const int count = 20_000;
        string[] lines = PropsWith([.. Enumerable.Repeat("    <RunAnalyzers>x", count), "    <RunAnalyzers>false</RunAnalyzers>"]);

        List<(int Line, int Column, string? Text)> elements = Elements(lines);

        Assert.Equal(count + 1, elements.Count);
        Assert.All(elements.Take(count), e => Assert.Null(e.Text));
        Assert.Equal((count + 3, 5, "false"), elements[^1]);
    }

    [Fact]
    public void ManyClosedElementsOverTheLines_EachReadsItsOwnText()
    {
        const int count = 10_000;
        List<string> body = [];
        for (int i = 0; i < count; i++)
        {
            body.AddRange(["    <RunAnalyzers>", i % 2 is 0 ? "      true" : "      false", "    </RunAnalyzers>"]);
        }

        List<(int Line, int Column, string? Text)> elements = Elements(PropsWith([.. body]));

        Assert.Equal(count, elements.Count);
        Assert.Equal(count / 2, elements.Count(e => e.Text is "\n      false\n    "));
        Assert.Equal((3 + (3 * (count - 1)), 5, "\n      false\n    "), elements[^1]);
    }

    // A line of N unfinished open tags: each tag's '>' is looked for up to the next '<' only (#1246), so the line is read
    // once, not N times. No read-count seam, so the row pins the result on a large N: every broken tag is indexed at its
    // own column and the element after them is read.
    [Fact]
    public void ALineOfManyUnfinishedOpenTags_IndexesEachAndReadsTheElementAfterThem()
    {
        const int count = 50_000;
        string line = "    " + string.Concat(Enumerable.Repeat("<a ", count)) + "<RunAnalyzers>false</RunAnalyzers>";
        string[] lines = PropsWith(line);

        BuildFileIndex index = CacheOf(lines).GetBuildFileIndex(File);

        IReadOnlyList<(int Line, int Column)> opens = index.ElementOpens["a"];
        Assert.Equal(count, opens.Count);
        Assert.Equal((3, 5), opens[0]);
        Assert.Equal((3, 5 + (3 * (count - 1))), opens[^1]);
        Assert.Equal([(3, ColumnOf(line, "<RunAnalyzers>"), "false")], Elements(lines));
    }

    // ---- the value MSBuild evaluates (Utilities.GetXmlNodeInnerContents), each row measured with
    // dotnet msbuild -getProperty on the spelling ----

    // Inner text: no markup but comments, or the content starts with a CDATA section (after whitespace).
    [Theory]
    [InlineData("fal<!-- x -->se", "false")]
    [InlineData("<!-- </RunAnalyzers> -->false", "false")]
    [InlineData("fal<!--x--> <!--y-->se", "false")]
    [InlineData("fal<!---->&#32;<!---->se", "fal se")]
    [InlineData("<![CDATA[fal]]>se", "false")]
    [InlineData("<![CDATA[]]>fal<D>se</D>", "false")]
    [InlineData(" <![CDATA[ ]]> <D>true</D>", " true")]
    [InlineData("<![CDATA[tr]]> <![CDATA[ue]]>", "true")]
    public void TheInnerText_IsTheValue(string text, string expected) =>
        Assert.Equal([(3, 5, expected)], Elements(PropsWith($"    <RunAnalyzers>{text}</RunAnalyzers>")));

    // Raw inner XML: any other markup (a child element, a processing instruction, a comment before the CDATA section).
    [Theory]
    [InlineData("true<D>true</D>")]
    [InlineData("<!--x--><![CDATA[false]]>")]
    [InlineData("fal<?pi x?>se")]
    [InlineData("<?pi <!-- ?>")]
    public void OtherMarkup_MakesTheValueTheRawInnerXml(string text)
    {
        string[] lines = PropsWith($"    <EnforceCodeStyleInBuild>{text}</EnforceCodeStyleInBuild>");

        Assert.Equal([(3, 5, text)], Elements(lines, "EnforceCodeStyleInBuild"));
    }

    // Fails on 6652258a: the reader stopped at the inner open tag and read "true" for both elements; MSBuild's outer
    // value is the raw "true<E>true</E>". The outer one is unknown now (null: anchored), the inner one is its own.
    [Fact]
    public void TheSameElementNested_TheOuterValueIsUnknown()
    {
        const string line = "    <EnforceCodeStyleInBuild>true<EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>"
            + "</EnforceCodeStyleInBuild>";

        Assert.Equal(
            [(3, 5, null), (3, ColumnOf(line, "<EnforceCodeStyleInBuild>true</"), "true")],
            Elements(PropsWith(line), "EnforceCodeStyleInBuild"));
    }

    // Fails on 6652258a: entity references were not decoded ("&#102;alse" is false to MSBuild).
    [Theory]
    [InlineData("&#102;alse", "false")]
    [InlineData("fals&#101;", "false")]
    [InlineData("&#x66;alse", "false")]
    [InlineData("&#0;", "\0")]
    [InlineData("&#32;true", " true")]
    [InlineData("&#160;true", "\u00a0true")]
    [InlineData("&#9;true", "\ttrue")]
    [InlineData("a &lt; b &amp; &gt;&quot;&apos;", "a < b & >\"'")]
    public void EntityReferences_AreDecoded(string text, string expected) =>
        Assert.Equal([(3, 5, expected)], Elements(PropsWith($"    <RunAnalyzers>{text}</RunAnalyzers>")));

    // The value cannot be known: the caller takes the strict side.
    [Theory]
    [InlineData("    <RunAnalyzers>&e;</RunAnalyzers>")]
    [InlineData("    <RunAnalyzers>&#X66;alse</RunAnalyzers>")]
    [InlineData("    <RunAnalyzers>&#x110000;</RunAnalyzers>")]
    [InlineData("    <RunAnalyzers>a & b</RunAnalyzers>")]
    [InlineData("    <RunAnalyzers>true")]
    [InlineData("    <RunAnalyzers>true<D>")]
    public void AnUnknownValue_IsNull(string line) =>
        Assert.Equal([(3, 5, null)], Elements(PropsWith(line)));

    [Fact]
    public void AnElementTheFileEndsIn_IsNull() =>
        Assert.Equal([(2, 3, null)], Elements(["<Project>", "  <RunAnalyzers>false"]));

    // A child's close tag whose '>' is on the next line belongs to the child.
    [Fact]
    public void AChildCloseTagSplitAcrossLines_IsTheChilds()
    {
        Assert.Equal(
            [(3, 5, "false")],
            Elements(PropsWith("    <RunAnalyzers><![CDATA[]]>fal<D>se</D", "    ></RunAnalyzers>")));
    }

    // ---- processing instructions, DOCTYPE and attribute values do not hide the elements after them ----

    // Fails on 6652258a: the "<!--" inside the processing instruction started a comment that never ended, so no element
    // after it was indexed.
    [Fact]
    public void AProcessingInstructionHoldingACommentOpener_HidesNoElement()
    {
        string[] lines = PropsWith(
            "    <G><?pi <!-- ?></G>",
            "    <RunAnalyzers>false</RunAnalyzers>",
            "    <PropertyGroup Label=\"-->\" />",
            "    <RunAnalyzers>false</RunAnalyzers>");

        Assert.Equal([(4, 5, "false"), (6, 5, "false")], Elements(lines));
        Assert.Equal([(3, 5, "<?pi <!-- ?>")], Elements(lines, "G"));
    }

    // Fails on 6652258a: the "<![CDATA[" inside the processing instruction started a CDATA section.
    [Fact]
    public void AProcessingInstructionHoldingACdataOpener_HidesNoElement()
    {
        const string line = "    <?pi <![CDATA[ ?><RunAnalyzers>false</RunAnalyzers>";

        Assert.Equal([(3, ColumnOf(line, "<RunAnalyzers>"), "false")], Elements(PropsWith(line, "    <X a=\"]]>\" />")));
    }

    [Fact]
    public void AProcessingInstructionOverTheLines_HidesNoElement()
    {
        Assert.Equal(
            [(5, 5, "false")],
            Elements(PropsWith("    <?pi <!--", "    <RunAnalyzers>true</RunAnalyzers> ?>", "    <RunAnalyzers>false</RunAnalyzers>")));
    }

    // MSBuild loads a DOCTYPE with an internal subset (measured); its quoted values, comments and processing
    // instructions do not start anything outside it.
    [Fact]
    public void ADoctypeWithAnInternalSubset_HidesNoElement()
    {
        string[] lines =
        [
            "<!DOCTYPE Project [ <!ENTITY e \"<!-- -->\"> <!-- x \" --> <?pi <!-- ?>",
            "  <!ENTITY f '<![CDATA['> ]>",
            "<Project>",
            "  <PropertyGroup>",
            "    <RunAnalyzers>false</RunAnalyzers>",
            "  </PropertyGroup>",
            "</Project>",
        ];

        Assert.Equal([(5, 5, "false")], Elements(lines));
    }

    // MSBuild loads the attribute value (measured); a '<' cannot stand in one.
    [Fact]
    public void AttributeValuesHoldingMarkupClosers_HideNoElement()
    {
        string[] lines =
        [
            "<Project>",
            "  <PropertyGroup Label=\"a --> ]]> > ?>\">",
            "    <X Condition='\"' />",
            "    <RunAnalyzers>false</RunAnalyzers>",
            "  </PropertyGroup>",
            "</Project>",
        ];

        Assert.Equal([(4, 5, "false")], Elements(lines));
    }

    // ---- padding and xml:space (round 2) ----

    // MSBuild keeps the padding of a value ("'$(P)' == 'true'" is false for each; measured).
    [Theory]
    [InlineData("    <EnforceCodeStyleInBuild> true </EnforceCodeStyleInBuild>", " true ")]
    [InlineData("    <EnforceCodeStyleInBuild>&#32;true</EnforceCodeStyleInBuild>", " true")]
    [InlineData("    <EnforceCodeStyleInBuild>\u00a0true\u00a0</EnforceCodeStyleInBuild>", "\u00a0true\u00a0")]
    public void APaddedValue_KeepsItsPadding(string line, string expected) =>
        Assert.Equal([(3, 5, expected)], Elements(PropsWith(line), "EnforceCodeStyleInBuild"));

    [Fact]
    public void AValueOverTheLines_KeepsItsLineBreaks()
    {
        string[] lines = PropsWith("    <EnforceCodeStyleInBuild>", "      true", "    </EnforceCodeStyleInBuild>");

        Assert.Equal([(3, 5, "\n      true\n    ")], Elements(lines, "EnforceCodeStyleInBuild"));
    }

    // xml:space="preserve" on <Project> keeps whitespace-only text nodes: MSBuild reads "tr ue", "fal se" and " true"
    // (measured). The scan does not read the attribute, so in a file that spells xml:space a value that would drop such
    // a node is unknown (null: anchored); xml:space="default" (MSBuild: "true") is unknown too, the strict side.
    [Theory]
    [InlineData("preserve")]
    [InlineData("default")]
    public void XmlSpaceOnTheProject_LeavesAValueThatDropsWhitespaceUnknown(string space)
    {
        string[] lines =
        [
            $"<Project xml:space=\"{space}\"",
            "><PropertyGroup",
            "><EnforceCodeStyleInBuild><![CDATA[tr]]> <![CDATA[ue]]></EnforceCodeStyleInBuild",
            "><EnforceCodeStyleInBuild>tr<!-- --> <!-- -->ue</EnforceCodeStyleInBuild",
            "><EnforceCodeStyleInBuild> <![CDATA[true]]></EnforceCodeStyleInBuild",
            "><EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild",
            "></PropertyGroup",
            "></Project>",
        ];

        Assert.Equal([(3, 2, null), (4, 2, null), (5, 2, null), (6, 2, "true")], Elements(lines, "EnforceCodeStyleInBuild"));
    }

    // Linear: a reference's ';' is looked for up to the next '&' only (no read-count seam: pinned on a large N).
    [Fact]
    public void ALineOfAmpersands_DecodesInLinearTime()
    {
        string line = new('&', 200_000);
        List<int> sources = [];

        Assert.Equal(line, XmlEntityText.DecodeLine(line, sources));
        Assert.Equal(line.Length, sources.Count);
    }

    // ---- the VersionOverride reader: one pass over the file (#1283) ----

    // The reader of SY-VERSIONOVERRIDE over one file, run on the cache (it is private to RepositoryChecks): every location
    // it found (#1283 minor 8: each matching element; since fba939c1 every element that spells a VersionOverride or may
    // copy items, whatever its name), empty when the file has none.
    private static (int Line, int Column)[] VersionOverrideLocations(BypassFileCache cache)
    {
        Type reader = typeof(RepositoryChecks).GetNestedType("VersionOverrideFileReader", BindingFlags.NonPublic)!;
        MethodInfo read = reader.GetMethod("Read", BindingFlags.Public | BindingFlags.Static)!;
        IEnumerable<object> matches = (IEnumerable<object>)read.Invoke(null, [File, cache])!;
        return [.. matches.Select(static m => ((int)m.GetType().GetProperty("StartLine")!.GetValue(m)!, (int)m.GetType().GetProperty("StartColumn")!.GetValue(m)!))];
    }

    // Many PackageReference elements on one line and over the lines: each physical line is read once, so the read count
    // is the line count of the file (the per-element reader read each element's own lines again).
    [Theory]
    [InlineData(1)]
    [InlineData(200)]
    [InlineData(2_000)]
    public void ManyPackageReferences_OnALineAndOverTheLines_ReadEachLineOnce(int count)
    {
        string oneLine = string.Concat(Enumerable.Range(0, count).Select(static i => string.Create(CultureInfo.InvariantCulture, $"<PackageReference Include=\"Line{i}\"><Version>1.0.0</Version></PackageReference>")));
        List<string> lines = ["<Project>", "  <ItemGroup>", "    " + oneLine];
        for (int i = 0; i < count; i++)
        {
            lines.AddRange([string.Create(CultureInfo.InvariantCulture, $"    <PackageReference Include=\"Pkg{i}\">"), "      <Version>1.0.0</Version>", "    </PackageReference>"]);
        }

        lines.AddRange(["    <PackageReference Include=\"Sy11a.Analyzers\" VersionOverride=\"0.1.0\" />", "  </ItemGroup>", "</Project>"]);
        BypassFileCache cache = CacheOf([.. lines]);
        int lineCount = cache.GetLines(File).Length;

        Assert.Equal([(4 + (3 * count), 5)], VersionOverrideLocations(cache));
        Assert.Equal(lines.Count, lineCount);
        Assert.Equal(lineCount, cache.LineReads);
    }

    // A file without a VersionOverride is read to its end, still once per line (since fba939c1 another package's
    // VersionOverride anchors too, so the row's file spells none).
    [Fact]
    public void AFileWithoutTheOverride_IsReadToItsEndOncePerLine()
    {
        string[] lines = ["<Project>", "  <ItemGroup>", "    <PackageReference Include=\"A\" /><PackageReference Include=\"B\" Version=\"1\" />", "  </ItemGroup>", "</Project>"];
        BypassFileCache cache = CacheOf(lines);

        Assert.Empty(VersionOverrideLocations(cache));
        Assert.Equal(lines.Length, cache.LineReads);
    }
}
