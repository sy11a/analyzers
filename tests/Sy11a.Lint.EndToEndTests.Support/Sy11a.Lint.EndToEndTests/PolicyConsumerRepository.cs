using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// A temporary repository that consumes the packed Sy11a.Analyzers (see <see cref="PackedPolicy.Apply"/>), with an empty
/// Directory.Packages.props and this repository's global.json. <see cref="Root"/> sits one level below
/// <see cref="Wrapper"/>, which holds the NuGet.config (see <see cref="PackedPolicy.WriteNuGetConfig"/>); disposing deletes both.
/// </summary>
public sealed class PolicyConsumerRepository : IDisposable
{
    public PolicyConsumerRepository(PackedPolicy policy, string prefix)
        : this(policy, prefix, E2eRoot.Path)
    {
    }

    /// <summary>
    /// Like the other constructor, with the wrapper created under <paramref name="baseDirectory"/> instead of the temp path.
    /// </summary>
    public PolicyConsumerRepository(PackedPolicy policy, string prefix, string baseDirectory)
    {
        Wrapper = Path.Combine(baseDirectory, prefix + Guid.NewGuid().ToString("N"));
        Root = Path.Combine(Wrapper, "repo");
        _ = Directory.CreateDirectory(Root);
        policy.Apply(Root);
        File.WriteAllText(Path.Combine(Root, "Directory.Packages.props"), "<Project />");
        File.Copy(Path.Combine(FindRepositoryRoot(), "global.json"), Path.Combine(Root, "global.json"));
    }

    public string Wrapper { get; }

    public string Root { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Wrapper, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
