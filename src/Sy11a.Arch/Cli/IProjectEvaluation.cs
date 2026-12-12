namespace Sy11a.Arch.Cli;

// The MSBuild evaluation questions the arch checks ask about a project
// (#1369 S2b): its direct ProjectReference items (SYA1001/1002, the project
// graph, SYA1004's support closure), a property (SY-POLICYVERSION, SYA1004)
// and the full paths of an item list (SYA1004).
//
// ProjectReferenceReader answers them by evaluating, in the sandboxed load
// child only (Load.Child); RecordedProjectEvaluation answers them in the
// parent from the validated load result that recorded those answers. An evaluation that
// failed, and a project neither knows, throw ProjectEvaluationException,
// which the call sites map to SY-LOAD.
internal interface IProjectEvaluation
{
    IReadOnlyList<EvaluatedProjectReference> Read(string projectPath);

    string GetProperty(string projectPath, string name);

    IReadOnlyList<string> ReadItems(string projectPath, string itemName);
}
