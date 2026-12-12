namespace Sy11a.Deps.Inputs;

// One project of the head that was read whole (case 0011 R-062): its
// repository-relative path, `/`-separated, and the target frameworks
// its project file and nearest `Directory.Build.props` declare. A
// project the read refused is not here: the problem that withheld it
// is the answer, and the gate does not report on half a project. A
// record, because the project is data with value equality.
internal sealed record HeadProject(string Path, ProjectFrameworksResult Frameworks);
