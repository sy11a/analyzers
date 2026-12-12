# Windows acceptance fixture for the legacy profile (case 0006, R-096)

A small repository of old-style (non-SDK) .NET Framework projects and a set of change cases. The script
`Run-LegacyAcceptance.ps1` turns `repo/` into a git repository, applies one case at a time and runs
`sy11a-lint check --changed --workspace` against it, then compares the report with the case's `expected.json`.
It holds no code, names or packages from any private repository.


## The `.fixture` suffix

Every MSBuild file here (`*.csproj`, `*.props`, `*.targets`) is stored as `<name>.fixture`, for example
`Chained.csproj.fixture`. The script drops the suffix when it copies `repo/` and a case's `apply/`. Without it, this
repository's own gate would scan these files as its build files and fail on the gate tokens the cases use on purpose
(`CustomBeforeMicrosoftCommonTargets`, `TreatAsLocalProperty`). The layout below shows the names after the copy.

## Layout

```
fixtures/legacy-windows/
  README.md
  Run-LegacyAcceptance.ps1       the script (not part of the fixture files below)
  repo/                          the fixture repository; the script copies it, runs git init, commits it on `main`
    .gitignore                   bin/ obj/ packages/
    Legacy.sln                   all four projects
    Sdk.slnf                     solution filter: ModernLib + ModernApp only (the Linux dry run builds this)
    LegacyApp/                   old-style csproj, ToolsVersion 15.0, net48 (v4.8), explicit <Compile> items,
                                 packages.config (Newtonsoft.Json 13.0.3, HintPath ..\packages\...)
      Counter.cs                 holds a PRE-EXISTING CA1822 finding (Zero) on a line no case changes except 06
      Greeter.cs  Log.cs  Talk.cs  Properties/AssemblyInfo.cs
    ModernLib/                   SDK-style, netstandard2.0 (Calculator.cs)
    ModernApp/                   SDK-style, net8.0, ProjectReference to ModernLib (Total.cs)
    Chained/                     old-style csproj, net48; sets its own CustomBeforeMicrosoftCommonTargets to
      Chained.targets            Chained.targets, which writes obj\Debug\sy11a-chained.marker before CoreCompile
      Chain.cs  Properties/AssemblyInfo.cs
  workspace/
    gate.template.json           filled in by the script (placeholders below)
    BannedSymbols.txt            one house rule: M:System.Console.WriteLine(System.String);use Log.Write
  cases/
    NN-name/
      apply/                     files copied over the repository (added or replaced); absent when a case has none
      delete.txt                 optional: repository-relative paths to delete, one per line (no case uses it yet)
      BannedSymbols.txt          optional: replaces workspace/BannedSymbols.txt for this case only
      verdicts.yaml              optional: put in the workspace for this case only (no case ships one: case 07
                                 generates it, see verdictFromFailing)
      expected.json
```

Apart from the cases below, the base repository has no findings on the lines the cases change, so a finding in a
report is the case's doing. The one exception is the pre-existing CA1822 in `LegacyApp/Counter.cs`: it sits in a file
no case but 03 and 06 touches, so it is only counted (`unchangedFileFindings`) elsewhere.

## gate.template.json placeholders

The script writes `<WorkDir>/workspace/gate.json` from the template. Keys follow `WorkspaceSettings`
(`repository`, `targetBranch`, `build{tool, solution}`, `engine{version}`); `profile` and `build.properties` are left out.

| Placeholder | Value |
|---|---|
| `{{REPOSITORY}}` | absolute path of the git work-tree root `<WorkDir>/repo`, JSON-escaped (on Windows use forward slashes or `\\`) |
| `{{BUILD_TOOL}}` | `msbuild`, or `dotnet` for `-DryRun` |
| `{{SOLUTION}}` | `Legacy.sln`, or `Sdk.slnf` for `-DryRun` (relative to the repository) |
| `{{ENGINE_VERSION}}` | the installed tool's version, exactly the version the running `sy11a-lint` reports (the script's `-Version`) |

`targetBranch` is the literal `main`, the branch the script commits the base on.

## expected.json

```json
{
  "exitCode": 1,
  "failing": [ { "id": "RS0030", "file": "LegacyApp/Talk.cs", "messageContains": "use Log.Write" } ],
  "nearby":  [],
  "problems": [],
  "accepted": [],
  "sdkOnly": false,
  "verdictFromFailing": false
}
```

- `exitCode`: the exit code of `sy11a-lint check` (of the second run when `verdictFromFailing` is true).
- `failing`, `nearby`, `accepted`, `problems`: compared as sets. An entry is `id` plus `file`, plus
  `messageContains` (a substring of the finding's `message`) when given. Anything else in the report is ignored.
  - report mapping: `failing` and `nearby` entries have `ruleId` and `path` (repository-relative, `/`-separated);
    `accepted` entries hold the finding under `finding` (`finding.ruleId`, `finding.path`); `problems` entries have
    `id` and `message` and no file, so a `problems` entry here has no `file`.
  - `file` may be omitted (a `problems` entry), meaning the report entry has none to compare.
  - an empty list means the report's list must be empty (or absent, as `accepted` is when empty).
- `sdkOnly`: true marks a case the Linux dry run (`-DryRun`) runs: it needs only ModernLib and ModernApp.
- `windowsDotnetOnly`: true marks a case that runs only under `-DryRun` on Windows, the unsandboxed `dotnet` build.
  Elsewhere the script prints `SKIP` for it, and a skipped case counts neither as a pass nor as a fail. On Linux the
  build sandbox refuses the case's write before the compile, and the `msbuild` run records no compile-time hashes, so
  neither can show what the case tests.
- `verdictFromFailing`: true marks the verdict case. The script runs the gate once, copies the first failing
  finding's `symbol` and `bodyHash` (and `ruleId`) into the workspace's `verdicts.yaml`, runs again and compares the
  second run. The entry needs all five keys: `rule`, `symbol`, `bodyHash`, `reason` (any text), `approved`
  (`yyyy-MM-dd`, the day of the run).
- `markerFile` (case 08 only, added by this fixture): a repository-relative path the script must find after the gate's
  build. It proves the project's own `CustomBeforeMicrosoftCommonTargets` still ran under the inject (R-021).
  The path assumes the Debug configuration; `LegacyApp` and `Chained` are `AnyCPU`.

## The cases

| # | Case | Change | Expected |
|---|---|---|---|
| 01 | No change | none | exit 0, nothing failing |
| 02 | Finding on a changed line, old-style | `Greeter.cs` gets an instance method that does not use `this` | exit 1, CA1822 failing |
| 03 | Finding on an unchanged line of a changed file | only a comment in `Counter.cs` changes | exit 0, the old CA1822 (`Zero`) nearby |
| 04 | New file added to `<Compile>` items | `Extra.cs` with a CA1822, plus the csproj entry | exit 1, CA1822 failing in the new file |
| 05 | Banned call (house rule) | `Talk.cs` calls `Console.WriteLine(text)` | exit 1, RS0030 failing, message has `use Log.Write` |
| 06 | `#pragma warning disable` of a policy rule | pragma around `Counter.Zero` | exit 1, SY-SUPPRESS failing at the pragma (R-083) |
| 07 | Verdict accepts case 02's finding | same change as 02 | second run exit 0, CA1822 in `accepted` |
| 08 | Finding in `Chained` | `Chain.cs` gets an instance method | exit 1, CA1822 failing; `markerFile` exists |
| 09 | Finding in `ModernLib` (SDK-style) | `Calculator.cs` gets an instance method | exit 1, CA1822 failing (`sdkOnly`) |
| 10 | House-rule line without a message | case's own `BannedSymbols.txt`; a comment in `Calculator.cs` | exit 2, `SY-WORKSPACE` naming the line (`sdkOnly`) |
| 11 | Project undoes the inject's global `CustomAfterDirectoryBuildTargets` (old-style) | `Chained.csproj` declares `TreatAsLocalProperty="CustomAfterDirectoryBuildTargets"` and assigns it to its own `LocalHook.targets`; `Chain.cs` gets a CA1822 | exit 2, `SY-GRAPH` (fail closed: the reference-graph target of the inject is missing; never exit 0 or 1) |
| 12 | The same on an SDK-style project | `ModernLib.csproj` likewise, `Calculator.cs` gets a CA1822 | exit 2, `SY-GRAPH` (`sdkOnly`) |
| 13 | House-rules copy swapped for the compile | a root `Directory.Build.targets` overwrites the gate's read-only `BannedSymbols.txt` copy for ModernLib just before `CoreCompile` and puts the validated bytes back after it; a comment in `Calculator.cs` | exit 2, `SY-TRUST` "compiled a different file" (only the compile-time hash can see the swap); the file has to name the inject's property and target, so `SY-BUILDPROP` fails at `Directory.Build.targets` next to it (`sdkOnly`, `windowsDotnetOnly`) |

Cases 11 and 12 guard against failing open: the policy analyzers are never loaded, so there are no findings, and the
gate must not answer exit 0 or 1 (with at most a `SY-BUILDPROP` bypass) but fail closed with exit 2.

Rule IDs were picked against the policy at 0.21.0: CA1822 is an error in `Sy11a.Analyzers.globalconfig` (every rule
is, unless a line turns it off), RS0030 comes from the workspace's `BannedSymbols.txt` (R-070).

## Notes for the script

- Old-style projects with `packages.config` do not restore through `dotnet restore`; Newtonsoft.Json has to be
  restored before the gate builds (`msbuild -t:restore -p:RestorePackagesConfig=true Legacy.sln`, or `nuget restore`).
  The gate's `build.properties` allow-list does not carry `RestorePackagesConfig`, so this is a step of the script.
- `git switch -c case-NN main`, apply, run, then `git reset --hard` and `git clean -fdx` before the next case.
- The workspace is outside the repository (`<WorkDir>/workspace`); a case's own `BannedSymbols.txt` or
  `verdicts.yaml` is copied there for that case and the workspace's originals restored afterwards.

## The operator's run (Windows)

Needed once: Visual Studio 2022 17.8 or later (MSBuild), the .NET 10 SDK, git, PowerShell 7, and a NuGet source for
`https://nuget.pkg.github.com/sy11a/index.json` in the user's NuGet configuration with a `read:packages` token (the
same one the profile mode uses).

For every release that changes the inject targets (`sy11a.inject.targets`, `sy11a.inject.props` generation):

```powershell
git clone https://github.com/sy11a/sy11a_analyzers.git   # or: git -C sy11a_analyzers pull
cd sy11a_analyzers
git checkout v<x.y.z>
pwsh fixtures/legacy-windows/Run-LegacyAcceptance.ps1 -Version <x.y.z>
```

Then the dotnet-mode run, which builds `Sdk.slnf` with `build.tool: dotnet` and runs the `sdkOnly` cases, case 13
among them:

```powershell
pwsh fixtures/legacy-windows/Run-LegacyAcceptance.ps1 -Version <x.y.z> -DryRun
```

Paste the printed summary (the `PASS`/`FAIL` lines and the totals) into the release's issue.
Nothing else from the machine is needed.

On Linux, `-DryRun` builds `Sdk.slnf` with `build.tool: dotnet` and runs only the `sdkOnly` cases (case 13 prints
`SKIP`).
