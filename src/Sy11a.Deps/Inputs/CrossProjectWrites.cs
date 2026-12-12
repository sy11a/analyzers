using System.Globalization;

namespace Sy11a.Deps.Inputs;

// The one problem a crossing task leaves when nothing clears it
// (issue #993, ruling 2026-10-30): the shared tail both refusals
// compose around their own prefix — the evaluated-files walk names the
// project the file was read for, the two-file read names the project
// itself — naming the task, the file its call sits in and the line,
// the pieces every refusal of the head read carries. Every arm of the
// allowlist contract — R-a's `Projects` shapes, R-b's separator and
// escape shapes, R-c's names beside the equal-moniker carve-out —
// refuses through this one wording of the family; the R-d metadata and
// the R-f `Exec` and inline `UsingTask` strays carry their own tails
// beside it.
internal static class CrossProjectWrites
{
    public static string ProblemOf(MsBuildCrossProjectWrite write)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"the {write.Task} task at {RepositoryText.Quoted(write.Path)}:{write.Line} may set another project's target frameworks");
    }

    // The R-d stray: item metadata the .NET 10 `MSBuild` task binds
    // from an item of its `Projects` list, naming a property outside
    // the allowlist — the same family's tail, the metadata's own name
    // and the item's place.
    public static string MetadataProblemOf(MsBuildProperty metadata)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"the '{metadata.Name}' item metadata at {RepositoryText.Quoted(metadata.Path)}:{metadata.Line} may set another project's target frameworks");
    }

    // The R-f Exec stray: a command inside a `Target` that names a
    // build — the same family's tail, the task's own place.
    public static string ExecProblemOf(MsBuildExec exec)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"the Exec task at {RepositoryText.Quoted(exec.Path)}:{exec.Line} may set another project's target frameworks");
    }

    // The R-f inline-task stray: a `UsingTask` that carries a
    // `TaskFactory` and whose body names one of the escape tokens
    // (ruling 2 narrows the refusal to those) — code the gate reads as
    // text at most, named as the boundary it crosses, with the task's
    // own name when the element gives one.
    public static string CodeTaskProblemOf(MsBuildCodeTask task)
    {
        return task.TaskName is { } name
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"the UsingTask '{RepositoryText.Quoted(name)}' at {RepositoryText.Quoted(task.Path)}:{task.Line} carries a TaskFactory, an inline code task the gate does not read")
            : string.Create(
                CultureInfo.InvariantCulture,
                $"the UsingTask at {RepositoryText.Quoted(task.Path)}:{task.Line} carries a TaskFactory, an inline code task the gate does not read");
    }
}
