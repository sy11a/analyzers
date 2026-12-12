using System.Globalization;

namespace Sy11a.Deps.Inputs;

// One `Import` the reader collected at a place MSBuild never reads an
// `Import` from: its ancestry runs through a `Choose` branch — a
// `When`, an `Otherwise`, or the `Choose` itself — and `When` and
// `Otherwise` take only `Choose`, `ItemGroup` and `PropertyGroup` as
// children, so an `Import` under any of them is an evaluation error
// (MSB4067) and the project never evaluates. The reader refuses the
// place instead of folding its conditions (review #1090, M1): the
// record carries the file, the line and the name of the element that
// encloses the import — no condition text and no conditioned flag,
// for a place that never evaluates has no condition to judge — and
// both walks that consume the reader's documents refuse it by name,
// the evaluated-files walk (`HeadProjects.XmlFileOffender`) and the
// projects read's flatten (`PropsChain.FlattenedOfAsync`), so no fold
// of a `When`/`Otherwise` condition can ever turn an MSBuild-invalid
// place into a judged one.
internal sealed record MsBuildInvalidPlaceImport(string Path, int Line, string Place)
{
    // The one refusal both walks answer with — one wording for the
    // family, the way `HeadProjects.CappedImportProblem` is the one
    // wording of the follow cap: the import's place, and the enclosing
    // element that makes the place invalid.
    internal string Refusal()
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"the Import at {RepositoryText.Quoted(Path)}:{Line} sits inside a {RepositoryText.Quoted(Place)}, an element that takes no Import (MSB4067), so the gate refuses it");
    }
}
