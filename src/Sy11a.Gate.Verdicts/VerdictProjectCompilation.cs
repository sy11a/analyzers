using Microsoft.CodeAnalysis;

namespace Sy11a.Gate.Verdicts;

// One per-project compilation arch passes to `VerdictCompilations.FromCompilations`
// (case 0006 step 7 T4): arch loads its head compilations through MSBuildWorkspace
// and has no Csc command lines to parse, so it constructs `VerdictCompilations`
// directly from `LoadedProject`s. Project name is the file name without extension
// (lint's convention); target framework is the `(tfm)` suffix MSBuildWorkspace
// puts on `Project.Name` for a multi-targeted project (e.g. `Foo(net8.0)` ->
// `net8.0`), or the empty string for a single-target project. All TFMs of one
// project share the project name so the fail-closed check across TFMs in
// `VerdictCompilations.CheckAll` (per `CheckAcrossProjects`) treats them as one
// project.
public sealed record VerdictProjectCompilation(string ProjectName, string TargetFramework, Compilation Compilation);
