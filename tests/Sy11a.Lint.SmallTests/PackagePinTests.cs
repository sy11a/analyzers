using Sy11a.Lint.Cli;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The text rewrite behind <c>sy11a-lint bump</c> (R-043): only the value of the one Sy11a.Analyzers pin changes, every other
/// character stays as it was.
/// </summary>
public sealed class PackagePinTests
{
    private const string NewVersion = "0.22.0";

    private const string Pin = """<PackageVersion Include="Sy11a.Analyzers" Version="0.21.0" />""";

    /// <summary>
    /// Pins the rewrite finds, with the value it must report as the old version. Only that value may change, keeping its quote
    /// character.
    /// </summary>
    public static TheoryData<string, string> RewrittenPins()
    {
        return new()
        {
            // A PackageVersion pin.
            { Props(Pin), "0.21.0" },

            // A GlobalPackageReference pin, its version range included.
            { Props("""<GlobalPackageReference Include="Sy11a.Analyzers" Version="[0.21.0]" PrivateAssets="all" />"""), "[0.21.0]" },

            // Single-quoted attributes keep their quotes.
            { "<Project><ItemGroup><PackageVersion Include='Sy11a.Analyzers' Version='0.21.0' /></ItemGroup></Project>", "0.21.0" },

            // Version before Include.
            { "<Project><ItemGroup><PackageVersion Version=\"0.21.0\" Include=\"Sy11a.Analyzers\" /></ItemGroup></Project>", "0.21.0" },

            // Include in another case is still the pin.
            { "<Project><ItemGroup><PackageVersion Include=\"SY11A.analyzers\" Version=\"0.21.0\" /></ItemGroup></Project>", "0.21.0" },

            // A longer element name next to the real pin is left alone.
            { """
            <Project>
              <PackageVersions Include="Sy11a.Analyzers" Version="0.1.0" />
              <PackageVersion Include="Sy11a.Analyzers" Version="0.21.0" />
            </Project>
            """, "0.21.0" },

            // A quoted '>' in an attribute does not end the tag.
            { "<Project><ItemGroup><PackageVersion Condition=\"'$(A)' > '1'\" Include=\"Sy11a.Analyzers\" Version=\"0.21.0\" /></ItemGroup></Project>", "0.21.0" },

            // Apostrophes in comments around the pin do not hide it.
            { """
            <Project>
              <!-- Don't edit the pin by hand. -->
              <ItemGroup>
                <PackageVersion Include="Sy11a.Analyzers" Version="0.21.0" />
              </ItemGroup>
              <!-- It's bumped by sy11a-lint bump. -->
            </Project>
            """, "0.21.0" },

            // A single quote inside a double-quoted value does not end the value.
            { "<Project><PackageVersion Condition=\"'$(X)' == 'y'\" Version=\"0.21.0\" Include=\"Sy11a.Analyzers\" /></Project>", "0.21.0" },
        };
    }

    /// <summary>
    /// Texts the rewrite refuses, with up to two words its message must contain (empty when there is none to check).
    /// </summary>
    public static TheoryData<string, string, string> Refusals()
    {
        return new()
        {
            // No pin: the message names the package.
            { "<Project><ItemGroup><PackageVersion Include=\"Meziantou.Analyzer\" Version=\"2.0.1\" /></ItemGroup></Project>", "Sy11a.Analyzers", string.Empty },

            // An empty text.
            { string.Empty, string.Empty, string.Empty },

            // Two PackageVersion pins.
            { Props(Pin, """<PackageVersion Include="Sy11a.Analyzers" Version="0.20.0" />"""), "more than one", string.Empty },

            // One pin of each element.
            { Props(Pin, """<GlobalPackageReference Include="Sy11a.Analyzers" Version="0.21.0" />"""), "more than one", string.Empty },

            // A pin without a Version: the message names the missing attribute and the package.
            { "<Project><ItemGroup><PackageVersion Include=\"Sy11a.Analyzers\" /></ItemGroup></Project>", "Version", "Sy11a.Analyzers" },

            // A longer element name is not a pin.
            { "<Project><ItemGroup><PackageVersions Include=\"Sy11a.Analyzers\" Version=\"0.21.0\" /></ItemGroup></Project>", string.Empty, string.Empty },
        };
    }

    // A props file with the given elements in its one ItemGroup.
    private static string Props(params ReadOnlySpan<string> elements)
    {
        List<string> lines = ["<Project>", "  <ItemGroup>"];
        foreach (string element in elements)
        {
            lines.Add("    " + element);
        }

        lines.Add("  </ItemGroup>");
        lines.Add("</Project>");
        return string.Join('\n', lines);
    }

    // The rewrite of text gives expected (which must differ from it) and reports oldVersion as the version it replaced.
    private static void AssertRewrite(string text, string expected, string oldVersion)
    {
        Assert.NotEqual(text, expected, StringComparer.Ordinal);

        PackagePin.Outcome.Rewritten rewritten = Assert.IsType<PackagePin.Outcome.Rewritten>(PackagePin.Rewrite(text, NewVersion));

        Assert.Equal(expected, rewritten.Text, StringComparer.Ordinal);
        Assert.Equal(oldVersion, rewritten.OldVersion, StringComparer.Ordinal);
    }

    [Theory]
    [MemberData(nameof(RewrittenPins))]
    public void Pin_IsRewrittenKeepingEveryOtherCharacterAndTheOldVersionReported(string text, string oldVersion)
    {
        string expected = text
            .Replace($"\"{oldVersion}\"", $"\"{NewVersion}\"", StringComparison.Ordinal)
            .Replace($"'{oldVersion}'", $"'{NewVersion}'", StringComparison.Ordinal);

        AssertRewrite(text, expected, oldVersion);
    }

    [Fact]
    public void OtherPackagesAndEveryOtherByte_StayIdentical()
    {
        // CRLF line ends, tabs, a comment, an XML declaration, odd spacing around '=' and a pin that is neither first nor last:
        // the only difference may be the pinned value.
        string before = string.Join(
            "\r\n",
            "\U0000FEFF<?xml version=\"1.0\" encoding=\"utf-8\"?>",
            "<Project>",
            "\t<!-- <PackageVersion Include=\"Sy11a.Analyzers.Policy\" Version=\"9.9.9\" /> -->",
            "  <ItemGroup Label=\"analyzers\">",
            "    <PackageVersion Include=\"Meziantou.Analyzer\" Version=\"[2.0.1]\" />",
            "    <PackageVersion   Include = \"Sy11a.Analyzers\"\tVersion =  \"0.21.0\"/>",
            "    <PackageVersion Include=\"Sy11a.Analyzers.Policy\" Version=\"0.21.0\" />",
            "    <GlobalPackageReference Include=\"Roslynator.Analyzers\" Version=\"4.0.0\" />",
            "  </ItemGroup>",
            "</Project>",
            string.Empty);
        string expected = before.Replace("Version =  \"0.21.0\"", "Version =  \"0.22.0\"", StringComparison.Ordinal);

        AssertRewrite(before, expected, "0.21.0");
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public void Text_IsRefusedWithAMessage(string text, string firstWord, string secondWord)
    {
        PackagePin.Outcome.Failed failed = Assert.IsType<PackagePin.Outcome.Failed>(PackagePin.Rewrite(text, NewVersion));

        Assert.False(string.IsNullOrWhiteSpace(failed.Message));
        Assert.Contains(firstWord, failed.Message, StringComparison.Ordinal);
        Assert.Contains(secondWord, failed.Message, StringComparison.Ordinal);
    }
}
