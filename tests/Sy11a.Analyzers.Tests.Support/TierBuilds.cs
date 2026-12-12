using Xunit;
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Sy11a.Analyzers.Tests;

/// <summary>
/// Helpers for the test-tier consumers: fixtures whose project file ends in an <c>&lt;!--EXTRA--&gt;</c> marker that a
/// test replaces, and readers for what the build printed and stamped.
/// </summary>
internal static class TierBuilds
{
    private const string ExtraMarker = "<!--EXTRA-->";

    public static void Extend(string projectFile, string extra)
    {
        string text = File.ReadAllText(projectFile);
        Assert.Contains(ExtraMarker, text, StringComparison.Ordinal);
        File.WriteAllText(projectFile, text.Replace(ExtraMarker, extra, StringComparison.Ordinal));
    }

    /// <summary>
    /// What a test project adds to be xUnit v3 on Microsoft.Testing.Platform: an executable with the reference
    /// (its version comes from <see cref="UseCentralPackages"/>).
    /// </summary>
    public const string Xunit3 = "<PropertyGroup><OutputType>Exe</OutputType><GenerateGlobalProgramFile>false</GenerateGlobalProgramFile></PropertyGroup>"
        + "<ItemGroup><PackageReference Include=\"xunit.v3\" /><PackageReference Include=\"coverlet.MTP\" /></ItemGroup>";

    /// <summary>
    /// A test class that uses the fixture's <c>Greeter</c>, which becomes internal: in an executable a public type is
    /// CA1515, and an internal one nobody uses is MA0182; xunit's own suppressor takes the public test class.
    /// </summary>
    public static void AddXunit3Test(string projectDirectory, string greeterNamespace)
    {
        string greeter = Path.Combine(projectDirectory, "Greeter.cs");
        File.WriteAllText(greeter, File.ReadAllText(greeter).Replace("public static class", "internal static class", StringComparison.Ordinal));
        File.WriteAllText(
            Path.Combine(projectDirectory, "GreeterTests.cs"),
            $$"""
            using Xunit;

            namespace {{greeterNamespace}};

            public sealed class GreeterTests
            {
                [Fact]
                public void Hello_IsNotEmpty() => Assert.NotEmpty(Greeter.Hello());
            }
            """);
    }

    /// <summary>
    /// Moves the fixture to central package management, the shape SYT0004 asks for: the versions of the package and of
    /// xunit.v3 sit in a <c>Directory.Packages.props</c> next to the projects, and no project carries a <c>Version</c>.
    /// </summary>
    public static void UseCentralPackages(Consumer consumer)
    {
        foreach (string project in Directory.GetFiles(consumer.ProjectDirectory, "*.csproj", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(project);
            File.WriteAllText(project, text.Replace(" Version=\"$(Sy11aAnalyzersVersion)\"", string.Empty, StringComparison.Ordinal));
        }

        File.WriteAllText(
            Path.Combine(consumer.ProjectDirectory, "Directory.Packages.props"),
            """
            <Project>
              <PropertyGroup>
                <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
              </PropertyGroup>
              <ItemGroup>
                <PackageVersion Include="Sy11a.Analyzers" Version="$(Sy11aAnalyzersVersion)" />
                <PackageVersion Include="xunit.v3" Version="$(Xunit3Version)" />
                <PackageVersion Include="coverlet.MTP" Version="[10.1.0]" />
              </ItemGroup>
            </Project>
            """);
    }

    /// <summary>
    /// Writes a <c>Directory.Build.targets</c> above the fixture projects with the given properties, which MSBuild
    /// imports after the package's targets.
    /// </summary>
    public static void WriteBuildTargets(Consumer consumer, string properties)
    {
        string root = Directory.GetParent(consumer.ProjectDirectory)!.FullName;
        File.WriteAllText(Path.Combine(root, "Directory.Build.targets"), $"<Project><PropertyGroup>{properties}</PropertyGroup></Project>");
    }

    /// <summary>
    /// A property group with the given tier (<see langword="null"/>: none declared) and, optionally, the test-project flag.
    /// </summary>
    public static string Props(string? tier, bool isTestProject = false, string more = "")
    {
        return "<PropertyGroup>"
            + (isTestProject ? "<IsTestProject>true</IsTestProject>" : string.Empty)
            + (tier is null ? string.Empty : $"<Sy11aTestTier>{tier}</Sy11aTestTier>")
            + more
            + "</PropertyGroup>";
    }

    /// <summary>
    /// A tier with a trailing space. A property function keeps it; the build prints it so a test can see it arrived.
    /// </summary>
    public static string Padded(string tier) => $"$([System.String]::Concat('{tier}', ' '))";

    public const string ShowTier = "<Target Name=\"ShowTier\" BeforeTargets=\"CoreCompile\"><Message Importance=\"high\" Text=\"Tier=[$(Sy11aTestTier)]\" /></Target>";

    public static void AssertFailedWith(CommandResult result, string id)
    {
        Assert.True(result.ExitCode is not 0, "build unexpectedly succeeded:" + Environment.NewLine + result.Describe());
        Assert.True(result.Output.Contains($": error {id}:", StringComparison.Ordinal), $"no {id}:" + Environment.NewLine + result.Describe());
    }

    public static void AssertNoCompilerErrors(CommandResult result) =>
        Assert.False(result.Output.Contains(": error CS", StringComparison.Ordinal), "unexpected compiler error:" + Environment.NewLine + result.Describe());

    /// <summary>
    /// The lines of <paramref name="fileName"/> that the build reported with <paramref name="id"/>.
    /// </summary>
    public static HashSet<int> ReportedLines(CommandResult result, string id, string fileName)
    {
        HashSet<int> lines = [];
        foreach (string line in result.Output.Split('\n'))
        {
            int marker = line.IndexOf($": error {id}:", StringComparison.Ordinal);
            if (marker < 0)
            {
                continue;
            }

            string location = line[..marker];
            int open = location.LastIndexOf('(', StringComparison.Ordinal);
            if (open < 0 || !location[..open].EndsWith(fileName, StringComparison.Ordinal))
            {
                continue;
            }

            int comma = location.IndexOf(',', open, StringComparison.Ordinal);
            _ = lines.Add(int.Parse(location[(open + 1)..comma], CultureInfo.InvariantCulture));
        }

        return lines;
    }

    /// <summary>
    /// The 1-based numbers of the lines of a fixture source that carry one of the markers.
    /// </summary>
    public static HashSet<int> MarkedLines(string sourcePath, params string[] markers)
    {
        string[] lines = File.ReadAllLines(sourcePath);
        return [.. Enumerable.Range(1, lines.Length).Where(n => markers.Any(m => lines[n - 1].Contains(m, StringComparison.Ordinal)))];
    }

    /// <summary>
    /// The <c>AssemblyMetadata(key, value)</c> attributes of a built assembly, read from its metadata only
    /// (the dll is never loaded).
    /// </summary>
    public static List<(string Key, string Value)> ReadAssemblyMetadata(string dllPath)
    {
        using FileStream stream = File.OpenRead(dllPath);
        using PEReader peReader = new(stream);
        MetadataReader reader = peReader.GetMetadataReader();
        List<(string Key, string Value)> result = [];
        foreach (CustomAttributeHandle handle in reader.GetAssemblyDefinition().GetCustomAttributes())
        {
            CustomAttribute attribute = reader.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind is not HandleKind.MemberReference)
            {
                continue;
            }

            MemberReference constructor = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
            if (constructor.Parent.Kind is not HandleKind.TypeReference
                || reader.GetString(reader.GetTypeReference((TypeReferenceHandle)constructor.Parent).Name) is not "AssemblyMetadataAttribute")
            {
                continue;
            }

            BlobReader blob = reader.GetBlobReader(attribute.Value);
            if (blob.ReadUInt16() is not 1)
            {
                continue;
            }

            result.Add((blob.ReadSerializedString() ?? string.Empty, blob.ReadSerializedString() ?? string.Empty));
        }

        return result;
    }
}
