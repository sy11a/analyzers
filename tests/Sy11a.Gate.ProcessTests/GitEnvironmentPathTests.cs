using System.Diagnostics;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The <c>PATH</c> rows of <see cref="GitEnvironment"/> that set the process wide <c>PATH</c>: they run in the
/// <see cref="ProcessStateGroup"/> collection, serialised with every other test that reads or sets it.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitEnvironmentPathTests
{
    public static TheoryData<string> Methods => GitEnvironmentTests.Methods;

    [Theory]
    [MemberData(nameof(Methods))]
    public void ASymbolicLinkInPathReadsAsItsRealDirectoryAndNoOtherVariableChanges(string method)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");
        using ProcessStateScope state = new();
        string directory = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-envlink-").FullName);
        try
        {
            string real = Path.Combine(directory, "real");
            string link = Path.Combine(directory, "link");
            _ = Directory.CreateDirectory(real);
            _ = Directory.CreateSymbolicLink(link, real);
            ProcessStateScope.SetPath(link);

            ProcessStartInfo startInfo = new("git") { UseShellExecute = false };
            startInfo.Environment["SY11A_UNRELATED"] = "kept";
            Dictionary<string, string?> before = new(startInfo.Environment, StringComparer.Ordinal);

            GitEnvironmentTests.Run(method, startInfo);

            // PATH is rewritten on purpose (#921): the link reads as its real directory.
            Assert.Equal(real, startInfo.Environment["PATH"], StringComparer.Ordinal);
            Assert.Equal("kept", startInfo.Environment["SY11A_UNRELATED"]);

            // Every variable that was there and is not the gate's to remove (not PATH, not a git or strip-by-design name, not
            // the user config directory of a git child) is still there with its value, and nothing else appeared apart from the
            // gate's own GIT_* variables.
            Assert.All(
                before.Where(pair => pair.Key is not "PATH" && !GitEnvironmentTests.IsRemovedByDesign(method, pair.Key)),
                pair => Assert.Equal(pair.Value, startInfo.Environment[pair.Key]));
            Assert.All(
                startInfo.Environment.Where(pair => pair.Key is not "PATH" && !pair.Key.StartsWith("GIT_", StringComparison.Ordinal)),
                pair => Assert.Equal(before[pair.Key], pair.Value));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
