namespace Sy11a.Test.Mutation;

// One compile asset in `obj/project.assets.json` (R-091). `RelativePath` is
// the package-relative path (`<library path>/<asset>`), `PackageFolders` the
// list of folders the project's NuGet configuration knows about; the Cli side
// picks the folder the file actually lives in.
internal sealed record CompileAsset(string RelativePath, IReadOnlyList<string> PackageFolders);
