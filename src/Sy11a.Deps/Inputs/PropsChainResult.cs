namespace Sy11a.Deps.Inputs;

// The flattened props chain of one project (issue #966): the one
// document that stands for the whole chain — the nearest
// `Directory.Build.props` with every file its chain import pulls in
// spliced in at its place — or the problem that withheld it, never
// both. Null `Document` pairs with a problem and null `Problem` with a
// document, unlike `HeadProjects.BlobText`'s absent pair, for a chain
// is read only when the nearest props exists.
internal sealed record PropsChainResult(MsBuildDocument? Document, string? Problem)
{
    public static PropsChainResult Read(MsBuildDocument document) => new(document, Problem: null);

    public static PropsChainResult Refused(string problem) => new(Document: null, Problem: problem);
}
