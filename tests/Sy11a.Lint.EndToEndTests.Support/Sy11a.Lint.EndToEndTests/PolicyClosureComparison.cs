using System.Security.Cryptography;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// The installed tool's embedded closure against the installed sy11a.analyzers files (#1051): the closure's file lines of
/// the policy package ("&lt;tag&gt; sy11a.analyzers &lt;path&gt; &lt;SHA-256 hex&gt;"). The resource is stored uncompressed and
/// unencoded in the assembly, so its lines are read straight from the bytes (loading the tool needs an
/// AssemblyLoadContext, which no architecture rule allows here).
/// </summary>
internal static class PolicyClosureComparison
{
    internal static List<string> FindMismatches(string assemblyText, string packageFolder)
    {
        List<string> mismatches = [];
        int lines = 0;
        foreach (string line in assemblyText.Split('\n', StringSplitOptions.TrimEntries))
        {
            if (line.Split(' ') is not [{ Length: > 0 }, "sy11a.analyzers", string relative, { Length: 64 } expected])
            {
                continue;
            }

            lines++;
            string file = Path.Combine(packageFolder, relative);
            string actual = File.Exists(file) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))) : "(missing)";
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                mismatches.Add(relative + " embedded " + expected + " installed " + actual);
            }
        }

        Assert.True(lines > 0, "no sy11a.analyzers file line found in the installed tool's embedded closure");
        return mismatches;
    }
}
