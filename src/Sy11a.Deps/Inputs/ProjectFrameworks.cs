using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Sy11a.Deps.Inputs;

// Resolves the target frameworks of one project (case 0011 R-001, plan
// rulings "Target frameworks without a build" and "Which projects SYV0022
// reads") from the project's own flattened document and the flattened
// props chain above it (issues #966 and #986): the nearest
// `Directory.Build.props` and every file its imports pull in, and the
// project's own file with every literal import it pulls in, each read,
// parsed and flattened by the caller, one document per side in the
// evaluation's order. MSBuild evaluates
// the props first, so the project's own element is the last word;
// within a flattened document the last element wins, and a reference
// resolves against the definitions written
// before it. Each declared moniker carries the place its text was
// written — the element for its own literals, the definition that
// supplied a reference's text — which is where a SYV0022 finding points
// (plan ruling "Where a SYV0022 finding points"). What MSBuild evaluates
// at build time the gate does not guess: a condition, on the element or
// on a definition it references, a framework element outside a project's
// PropertyGroup, both property names at once, a property whose name
// overrides the moniker (`TargetFrameworkIdentifier`,
// `TargetFrameworkVersion`, ...) — wherever in the chain or the project
// it is written, under a `Target`, in an item's metadata, in a
// `ProjectExtensions` (review 1.4, item 1) — a property that moves the
// build files MSBuild imports (`CustomAfterMicrosoftCommonProps`,
// `DirectoryPackagesPropsPath`, ...) written anywhere the same way, a
// crossing task (issue #993, ruling 2026-10-30: any element inside a
// `Target` that carries a `Projects` attribute, judged by the
// allowlist contract), item metadata that names a property outside the
// cross-project allowlist (R-d), an `Exec` command that names a build
// and an inline `UsingTask` (R-f), an SDK whose targets the gate does not read, a reference the two
// documents do not define literally before it, an item or metadata
// reference or a property function, an import the gate did not open —
// the documents arrive flattened, the imports the walks followed
// spliced in at their place (issue #986) — that may change the
// frameworks or shadow a definition, and no declaration at all are each
// the one SYV-TFM problem naming the project and the value. Unreadable
// XML is `SafeXml`'s `TfmUnreadableException`, raised before the
// resolver sees a document, which the caller reports the same way.
// Partial because the GeneratedRegex source generator needs
// the partial declaration.
internal static partial class ProjectFrameworks
{
    private const int MaxLevels = 8;

    // The budget of one whole walk of a value: at most this many
    // references resolved across all its levels, and no one expansion
    // longer than this — a value that repeats a reference at every
    // level multiplies its size by the repetition at each step, and the
    // depth cap alone bounds neither the work nor the result.
    private const int MaxReferences = 256;
    private const int MaxExpandedLength = 4096;

    // The two sides in MSBuild's evaluation order: the flattened props
    // chain is imported before the project's own groups, so all of it
    // comes first, whichever values the project then overwrites.
    private const int PropsFile = 0;
    private const int ProjectFile = 1;

    // What the walk of an expanded value cannot replace, in the order the
    // check names them: an unclosed `$(...)`, an item reference `@(...)`,
    // an item metadata reference `%(...)` — none of them is a moniker.
    // A field, because a `foreach` collection expression has no target
    // type to write one into.
    private static readonly string[] _unevaluatedTokens = ["$(", "@(", "%("];

    // The SDKs the gate allows a project or its props to use
    // (review 2026-10-27): the .NET SDK family with its app
    // models, and the Aspire and MSTest SDKs this fleet builds with.
    // Every other SDK resolves to props and targets the gate does not
    // open — imports that may set the target frameworks after the body
    // — so any name not on this list is the one refusal that names it,
    // whatever its targets truly do (fail closed). SDK names are
    // compared ignoring case.
    private static readonly string[] _allowedSdks =
    [
        "Microsoft.NET.Sdk",
        "Microsoft.NET.Sdk.Web",
        "Microsoft.NET.Sdk.Worker",
        "Microsoft.NET.Sdk.Razor",
        "Microsoft.NET.Sdk.BlazorWebAssembly",
        "Microsoft.NET.Sdk.WindowsDesktop",
        "Aspire.AppHost.Sdk",
        "MSTest.Sdk",
    ];

    public static ProjectFrameworksResult Resolve(
        string projectPath,
        MsBuildDocument project,
        MsBuildDocument? props,
        Func<MsBuildCrossProjectWrite, bool>? exempts = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        try
        {
            return Resolved(projectPath, project, props, exempts);
        }
        catch (RegexMatchTimeoutException)
        {
            // A pattern's belt timeout fired: the project is not read
            // within it, which is the ordinary refusal naming the file,
            // never an exception that escapes.
            return ProjectFrameworksResult.Refused($"{projectPath}: a pattern timed out while reading");
        }
    }

    private static ProjectFrameworksResult Resolved(
        string projectPath,
        MsBuildDocument project,
        MsBuildDocument? props,
        Func<MsBuildCrossProjectWrite, bool>? exempts)
    {
        MsBuildTargetFramework? effective = EffectiveElement(props, project, out int effectiveFile);
        string? refusal = RefusalOf(props, project, effective, effectiveFile, projectPath, exempts);
        if (refusal is not null)
        {
            return ProjectFrameworksResult.Refused(refusal);
        }

        // The missing refusal has answered for a null element, so the
        // second branch is the unreachable belt that carries the same
        // message from its one source.
        return effective is { } winner
            ? Declared(winner, new EvaluationPosition(effectiveFile, winner.Order), EvaluationOf(props, project), projectPath)
            : ProjectFrameworksResult.Refused(MissingDeclaration(projectPath));
    }

    // The first refusal of the resolution chain, in its one place:
    // every stray the two documents carry, then the crossing tasks and
    // the R-d/R-f strays of the #993 contract, then the conditions,
    // the overriding and the import-hook names, the SDK allowlist, the
    // two names at once, the missing declaration, the surviving
    // imports — each the one problem naming the project when it is
    // the first.
    private static string? RefusalOf(
        MsBuildDocument? props,
        MsBuildDocument project,
        MsBuildTargetFramework? effective,
        int effectiveFile,
        string projectPath,
        Func<MsBuildCrossProjectWrite, bool>? exempts)
    {
        return StrayRefusal(props, project, projectPath)
            ?? StrayPropertyRefusal(props, project, projectPath)
            ?? ItemMetadataRefusal(props, project, projectPath)
            ?? ExecRefusal(props, project, projectPath)
            ?? CodeTaskRefusal(props, project, projectPath)
            ?? CrossProjectWriteRefusal(props, project, projectPath, exempts)
            ?? ConditionedRefusal(props, project, projectPath)
            ?? OverridingPropertyRefusal(props, project, projectPath)
            ?? ImportHookRefusal(props, project, projectPath)
            ?? SdkRefusal(props, project, projectPath)
            ?? BothNamesRefusal(props, project, projectPath)
            ?? MissingRefusal(effective, props, project, projectPath)
            ?? ImportRefusal(props, projectPath)
            ?? ImportRefusal(project, projectPath)
            ?? AfterPropsImportRefusal(effective, effectiveFile, project, projectPath);
    }

    // The element the evaluation ends with: the flattened project
    // document's last element when the project side declares one — the
    // project's own or one a followed import spliced in (issue #986)
    // — else the props'. Null when neither side declares — the
    // missing refusal's case. The out parameter names the side the
    // element was found in, the props or the project, which is its
    // place in the evaluation.
    private static MsBuildTargetFramework? EffectiveElement(MsBuildDocument? props, MsBuildDocument project, out int file)
    {
        if (LastElement(project.TargetFrameworks) is { } own)
        {
            file = ProjectFile;
            return own;
        }

        file = PropsFile;
        return props is null ? null : LastElement(props.TargetFrameworks);
    }

    private static MsBuildTargetFramework? LastElement(IReadOnlyList<MsBuildTargetFramework> elements)
        => elements is [.., { } last] ? last : null;

    // A `TargetFramework`/`TargetFrameworks` element outside the
    // property groups MSBuild evaluates — under a `Target`, inside an
    // item's metadata, in a `ProjectExtensions` — is never read as a
    // declaration: the build ignores it, so the first one is named and
    // refused, and the project fails closed instead of borrowing a
    // value the build never sees.
    private static string? StrayRefusal(MsBuildDocument? props, MsBuildDocument project, string projectPath)
    {
        MsBuildTargetFramework? stray = FirstStray(props) ?? FirstStray(project);
        return stray is { } element
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{projectPath}: the {element.Name} '{RepositoryText.Quoted(element.Value)}' at {element.Path}:{element.Line} is a {element.Name} outside a project PropertyGroup")
            : null;
    }

    private static MsBuildTargetFramework? FirstStray(MsBuildDocument? file)
        => file?.StrayTargetFrameworks is [{ } first, ..] ? first : null;

    // A definition of a watched name — one that overrides the moniker or
    // moves the build files MSBuild imports (`MsBuildFile`) — outside the
    // property groups MSBuild evaluates: under a `Target` it is set at
    // execution time, where it feeds reference resolution, and in an
    // item's metadata or a `ProjectExtensions` it is the same name the
    // gate refuses on sight, whatever the build truly does with it (fail
    // closed, review 1.4, item 1). The first one in document order is
    // the one problem.
    private static string? StrayPropertyRefusal(MsBuildDocument? props, MsBuildDocument project, string projectPath)
    {
        MsBuildProperty? stray = FirstStrayProperty(props) ?? FirstStrayProperty(project);
        return stray is { } property
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{projectPath}: sets {property.Name} '{RepositoryText.Quoted(property.Value)}' at {property.Path}:{property.Line} outside a project PropertyGroup")
            : null;
    }

    private static MsBuildProperty? FirstStrayProperty(MsBuildDocument? file)
        => file?.StrayProperties is [{ } first, ..] ? first : null;

    // Item metadata that names a property outside the cross-project
    // allowlist (issue #993, R-d of the ruling 2026-10-30): the .NET 10
    // `MSBuild` task binds the seven metadata names from each item of
    // its `Projects` list — an attribute or a child element, on any
    // item — beside its own parameters, so the first stray of the two
    // documents, the props chain's before the project's like every
    // stray, is the one problem.
    private static string? ItemMetadataRefusal(MsBuildDocument? props, MsBuildDocument project, string projectPath)
    {
        MsBuildProperty? stray = FirstMetadataStray(props) ?? FirstMetadataStray(project);
        return stray is { } metadata
            ? $"{projectPath}: {CrossProjectWrites.MetadataProblemOf(metadata)}"
            : null;
    }

    private static MsBuildProperty? FirstMetadataStray(MsBuildDocument? file)
        => file?.StrayItemMetadata is [{ } first, ..] ? first : null;

    // An `Exec` inside a `Target` whose `Command` names a build or
    // carries an expansion token (issue #993, R-f, review r45, M1): a
    // command line the gate reads as text may carry a
    // `-p:` switch it never sees, so the first of the two documents —
    // the props chain's before the project's — is the one problem.
    private static string? ExecRefusal(MsBuildDocument? props, MsBuildDocument project, string projectPath)
    {
        MsBuildExec? exec = FirstExec(props) ?? FirstExec(project);
        return exec is { }
            ? $"{projectPath}: {CrossProjectWrites.ExecProblemOf(exec)}"
            : null;
    }

    private static MsBuildExec? FirstExec(MsBuildDocument? file)
        => file?.Execs is [{ } first, ..] ? first : null;

    // A `UsingTask` that carries a `TaskFactory` and whose body names
    // an escape token (issue #993, R-f, narrowed by ruling 2): an
    // inline code task the gate reads as text at most, refused
    // wherever it sits — the first of the two documents is the one
    // problem, the props chain's before the project's.
    private static string? CodeTaskRefusal(MsBuildDocument? props, MsBuildDocument project, string projectPath)
    {
        MsBuildCodeTask? task = FirstCodeTask(props) ?? FirstCodeTask(project);
        return task is { }
            ? $"{projectPath}: {CrossProjectWrites.CodeTaskProblemOf(task)}"
            : null;
    }

    private static MsBuildCodeTask? FirstCodeTask(MsBuildDocument? file)
        => file?.CodeTasks is [{ } first, ..] ? first : null;

    // A crossing task (issue #993, ruling 2026-10-30): any element
    // inside a `Target` that carries a `Projects` attribute, judged by
    // the allowlist contract — where a list names one of the two
    // framework spellings the gate records the other project by its
    // own declaration while the build materializes the written moniker
    // in it — so the first write in the evaluation order, the props
    // chain's before the project's, like every stray, is the one
    // problem, naming the task, the file its call sits in and the
    // line. The `exempts` predicate answers the contract where it
    // needs the head's other projects, a read the walk owns and hands
    // in as the set of writes it cleared; with no predicate nothing is
    // cleared and every write refuses (fail closed), which is the
    // answer this pure two-file read gives on its own.
    private static string? CrossProjectWriteRefusal(
        MsBuildDocument? props,
        MsBuildDocument project,
        string projectPath,
        Func<MsBuildCrossProjectWrite, bool>? exempts)
    {
        foreach (MsBuildCrossProjectWrite write in Writes(props, project))
        {
            if (exempts?.Invoke(write) is not true)
            {
                return $"{projectPath}: {CrossProjectWrites.ProblemOf(write)}";
            }
        }

        return null;
    }

    // The cross-project writes of the two documents in MSBuild's
    // evaluation order: the props chain's first, the project's last.
    private static IEnumerable<MsBuildCrossProjectWrite> Writes(MsBuildDocument? props, MsBuildDocument project)
    {
        if (props is not null)
        {
            foreach (MsBuildCrossProjectWrite write in props.CrossProjectWrites)
            {
                yield return write;
            }
        }

        foreach (MsBuildCrossProjectWrite write in project.CrossProjectWrites)
        {
            yield return write;
        }
    }

    // A condition selects between values, and the gate does not guess
    // which side applies: any conditioned element in either file — the
    // condition on the element itself or on the `PropertyGroup` around
    // it — refuses, even when a later element would win the evaluation.
    private static string? ConditionedRefusal(MsBuildDocument? props, MsBuildDocument project, string projectPath)
    {
        foreach (MsBuildTargetFramework element in Elements(props, project))
        {
            if (element.Conditioned)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"{projectPath}: the {element.Name} '{RepositoryText.Quoted(element.Value)}' at {element.Path}:{element.Line} carries a Condition");
            }
        }

        return null;
    }

    // A property whose name starts with `TargetFramework` other than
    // the two the gate reads (`MsBuildFile.OverridesMoniker` names the
    // rule) overrides the moniker when MSBuild evaluates it, and the
    // same name written anywhere else is `StrayPropertyRefusal`'s
    // refusal above. The first definition in evaluation order
    // is the one problem, conditioned or not (review 1.4, item 1).
    private static string? OverridingPropertyRefusal(MsBuildDocument? props, MsBuildDocument project, string projectPath)
    {
        MsBuildProperty? overriding = FirstOverriding(props) ?? FirstOverriding(project);
        return overriding is { } property
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{projectPath}: sets {property.Name} '{RepositoryText.Quoted(property.Value)}' at {property.Path}:{property.Line}, which overrides the moniker")
            : null;
    }

    private static MsBuildProperty? FirstOverriding(MsBuildDocument? file)
    {
        if (file is null)
        {
            return null;
        }

        foreach (MsBuildProperty property in file.Properties)
        {
            if (MsBuildFile.OverridesMoniker(property.Name))
            {
                return property;
            }
        }

        return null;
    }

    // A definition of one of the import-hook properties in the project
    // or the props: it moves or removes a build file MSBuild imports
    // around the project, and the gate reads only the files the
    // standard import points at, so the first definition in evaluation
    // order — conditioned or not, for a condition selects between
    // values and the gate does not guess — is the one problem
    // (review 2026-10-27).
    private static string? ImportHookRefusal(MsBuildDocument? props, MsBuildDocument project, string projectPath)
    {
        MsBuildProperty? hook = FirstImportHook(props) ?? FirstImportHook(project);
        return hook is { } property
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{projectPath}: sets {property.Name} '{RepositoryText.Quoted(property.Value)}' at {property.Path}:{property.Line}, which changes the build files MSBuild imports")
            : null;
    }

    private static MsBuildProperty? FirstImportHook(MsBuildDocument? file)
    {
        if (file is null)
        {
            return null;
        }

        foreach (MsBuildProperty property in file.Properties)
        {
            if (MsBuildFile.IsImportHook(property.Name))
            {
                return property;
            }
        }

        return null;
    }

    // An SDK the allowlist does not carry, in the project or the
    // props: MSBuild resolves the SDK's props and targets into the
    // evaluation as imports the gate does not open — they come after
    // the body, where they may set the frameworks or the properties
    // that override the moniker — so the first name off the list is
    // the one problem, whichever of the three elements wrote it
    // (review 2026-10-27).
    private static string? SdkRefusal(MsBuildDocument? props, MsBuildDocument project, string projectPath)
    {
        MsBuildSdk? refused = FirstRefusedSdk(props) ?? FirstRefusedSdk(project);
        return refused is { } sdk
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{projectPath}: uses the SDK '{RepositoryText.Quoted(sdk.Name)}' at {sdk.Path}:{sdk.Line}, whose targets the gate does not read")
            : null;
    }

    private static MsBuildSdk? FirstRefusedSdk(MsBuildDocument? file)
    {
        if (file is null)
        {
            return null;
        }

        foreach (MsBuildSdk sdk in file.Sdks)
        {
            if (!IsAllowedSdk(sdk.Name))
            {
                return sdk;
            }
        }

        return null;
    }

    private static bool IsAllowedSdk(string name)
    {
        foreach (string allowed in _allowedSdks)
        {
            if (string.Equals(allowed, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // `TargetFramework` and `TargetFrameworks` both effective is a
    // configuration the SDK resolves its own way at build time; the gate
    // names both values instead of picking one.
    private static string? BothNamesRefusal(MsBuildDocument? props, MsBuildDocument project, string projectPath)
    {
        MsBuildTargetFramework? singular = LastNamed(props, project, "TargetFramework");
        MsBuildTargetFramework? plural = LastNamed(props, project, "TargetFrameworks");
        return singular is { } one && plural is { } many
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{projectPath}: both TargetFramework '{RepositoryText.Quoted(one.Value)}' at {one.Path}:{one.Line} and TargetFrameworks '{RepositoryText.Quoted(many.Value)}' at {many.Path}:{many.Line}")
            : null;
    }

    // The last element of one name across the chain and the project in
    // evaluation order: a name the project declares has its last word
    // there.
    private static MsBuildTargetFramework? LastNamed(MsBuildDocument? props, MsBuildDocument project, string name)
        => LastNamed(project.TargetFrameworks, name) ?? (props is null ? null : LastNamed(props.TargetFrameworks, name));

    private static MsBuildTargetFramework? LastNamed(IReadOnlyList<MsBuildTargetFramework> elements, string name)
    {
        for (int at = elements.Count - 1; at >= 0; at--)
        {
            // MSBuild property names are case-insensitive.
            if (string.Equals(elements[at].Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return elements[at];
            }
        }

        return null;
    }

    // No element on either side: the declaration is missing, and an
    // import the gate did not open — a followed import's content
    // stands in its place instead (issue #986) — an `Import` of a
    // props, of a targets file, may be where it comes from, so the
    // problem names the first one when there is one.
    private static string? MissingRefusal(
        MsBuildTargetFramework? effective,
        MsBuildDocument? props,
        MsBuildDocument project,
        string projectPath)
    {
        if (effective is not null)
        {
            return null;
        }

        MsBuildImport? import = FirstImport(props) ?? FirstImport(project);
        return import is { }
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{MissingDeclaration(projectPath)}; the Import at {import.Path}:{import.Line} may bring one")
            : MissingDeclaration(projectPath);
    }

    // The plain missing-declaration message, in one place: the missing
    // refusal builds on it, and the resolver's belt branch repeats it.
    private static string MissingDeclaration(string projectPath)
        => $"{projectPath}: no target framework is declared";

    private static MsBuildImport? FirstImport(MsBuildDocument? file)
        => file?.Imports is [{ } first, ..] ? first : null;

    // The surviving imports — the ones the gate did not open, a
    // followed import spliced in at its place instead (issue #986) —
    // of one side that has its own effective element: an `Import`
    // that closes after the element in the side's evaluation order is
    // evaluated after it and may change the frameworks, so it is the
    // one problem — the lines the two are written at name the places,
    // the flattened order judges them (review 1.4, item 5), for an
    // element that opens before the element may still close after it.
    // A side that declares nothing of its own has no element to come
    // after: the project's imports are judged by
    // `AfterPropsImportRefusal`, the props' by the missing refusal of
    // the pair.
    private static string? ImportRefusal(MsBuildDocument? file, string projectPath)
    {
        if (file is null || LastElement(file.TargetFrameworks) is not { } last)
        {
            return null;
        }

        foreach (MsBuildImport import in file.Imports)
        {
            if (import.Order > last.Order)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"{projectPath}: the Import at {import.Path}:{import.Line} comes after the target framework '{RepositoryText.Quoted(last.Value)}' at {last.Path}:{last.Line}");
            }
        }

        return null;
    }

    // The effective element is the props' when the project side
    // declares none of its own — the project's elements and its
    // followed imports' alike (issue #986) — and MSBuild evaluates the
    // project's own surviving `Import`s after the props: any of them —
    // a `.props`, a `.targets` — may change the frameworks the gate
    // would otherwise report, so the first one is the one problem,
    // whatever its line. The message names the file the effective
    // element is written in — the props' own or one a followed import
    // spliced into the chain, whichever it is (review r34, m4) — and
    // that file as the declarer, never the side's name alone.
    private static string? AfterPropsImportRefusal(
        MsBuildTargetFramework? effective,
        int effectiveFile,
        MsBuildDocument project,
        string projectPath)
    {
        if (effective is null || effectiveFile == ProjectFile || project.Imports is not [{ } first, ..])
        {
            return null;
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{projectPath}: the Import at {first.Path}:{first.Line} is evaluated after the {effective.Name} '{RepositoryText.Quoted(effective.Value)}' that {effective.Path}:{effective.Line} declares and may change it");
    }

    // The whole evaluation the walk of a value steps through: every
    // definition the chain and the project make, each name's in
    // evaluation order, and the imports of both at theirs. The
    // conditioned definitions are kept in it — the walk refuses those
    // by name — so nothing the files write is dropped on the way in.
    private static Evaluation EvaluationOf(MsBuildDocument? props, MsBuildDocument project)
    {
        // MSBuild property names are case-insensitive.
        Dictionary<string, List<Definition>> definitions = [with(StringComparer.OrdinalIgnoreCase)];
        AddDefinitions(definitions, props, PropsFile);
        AddDefinitions(definitions, project, ProjectFile);
        List<PositionedImport> imports = [];
        AddImports(imports, props, PropsFile);
        AddImports(imports, project, ProjectFile);
        return new(definitions, imports);
    }

    private static void AddDefinitions(Dictionary<string, List<Definition>> definitions, MsBuildDocument? file, int fileRank)
    {
        if (file is null)
        {
            return;
        }

        foreach (MsBuildProperty property in file.Properties)
        {
            if (!definitions.TryGetValue(property.Name, out List<Definition>? named))
            {
                named = [];
                definitions[property.Name] = named;
            }

            named.Add(new(property, new EvaluationPosition(fileRank, property.Order)));
        }
    }

    private static void AddImports(List<PositionedImport> imports, MsBuildDocument? file, int fileRank)
    {
        if (file is null)
        {
            return;
        }

        foreach (MsBuildImport import in file.Imports)
        {
            imports.Add(new(import, new EvaluationPosition(fileRank, import.Order)));
        }
    }

    // The declared frameworks of the winning element: its value with the
    // references resolved — against the definitions written before the
    // element, in evaluation order — then split on ';', trimmed, the
    // empty parts dropped, each moniker at the place its text is
    // written (plan ruling "Where a SYV0022 finding points"): the
    // element for a part that is its own literal, the definition that
    // supplied a part a reference resolved to. A value that resolves
    // to nothing at all is the missing declaration.
    private static ProjectFrameworksResult Declared(
        MsBuildTargetFramework winner,
        EvaluationPosition before,
        Evaluation evaluation,
        string projectPath)
    {
        ExpansionBudget budget = new();
        TextPlace elementPlace = new(winner.Path, winner.Line);
        Expansion expansion = Expanded(winner.Value, evaluation, path: [], depth: 0, budget: budget, element: winner, projectPath, before, writtenAt: elementPlace);
        if (expansion.Refusal is { } refused)
        {
            return ProjectFrameworksResult.Refused(refused);
        }

        string expanded = expansion.Value ?? string.Empty;
        List<DeclaredFramework> frameworks = [];
        foreach ((string moniker, TextPlace place) in PartsOf(expanded, expansion.Spans, elementPlace))
        {
            frameworks.Add(new DeclaredFramework(moniker, place.Path, place.Line));
        }

        return frameworks.Count is 0
            ? ProjectFrameworksResult.Refused(string.Create(
                CultureInfo.InvariantCulture,
                $"{projectPath}: the {winner.Name} '{RepositoryText.Quoted(winner.Value)}' at {winner.Path}:{winner.Line} states no framework"))
            : ProjectFrameworksResult.Declared(frameworks);
    }

    // The parts of an expanded value, as `TargetFrameworks` splits
    // them: on ';', trimmed, the empty parts dropped, and each part
    // at the place its text is written. The split is walked by hand
    // because each part needs its place in the whole, which
    // `string.Split` does not give back.
    private static IEnumerable<(string Moniker, TextPlace Place)> PartsOf(string expanded, IReadOnlyList<TextSpan> spans, TextPlace elementPlace)
    {
        int at = 0;
        while (at < expanded.Length)
        {
            int semicolon = expanded.IndexOf(';', at, StringComparison.Ordinal);
            int end = semicolon < 0 ? expanded.Length : semicolon;
            (int from, int to) = Trimmed(expanded, at, end);
            if (to > from)
            {
                yield return (expanded[from..to], PlaceOf(spans, from, to, elementPlace));
            }

            at = semicolon < 0 ? expanded.Length : semicolon + 1;
        }
    }

    private static (int From, int To) Trimmed(string expanded, int from, int to)
    {
        while (from < to && char.IsWhiteSpace(expanded[from]))
        {
            from++;
        }

        while (to > from && char.IsWhiteSpace(expanded[to - 1]))
        {
            to--;
        }

        return (from, to);
    }

    // The place one part's finding points at: the first span of its
    // text that a definition supplied — a reference is text the
    // repository wrote elsewhere, and that definition is where the
    // value is written — and the element's own place when every
    // character of the part is the element's literal.
    private static TextPlace PlaceOf(IReadOnlyList<TextSpan> spans, int from, int to, TextPlace elementPlace)
    {
        foreach (TextSpan span in spans)
        {
            if (span.Start < to && span.Start + span.Length > from && span.Place != elementPlace)
            {
                return span.Place;
            }
        }

        return elementPlace;
    }

    // One value with its `$(Name)` references resolved: every reference
    // must name a plain name the two files define literally before the
    // place it stands, and the definitions resolve through each other
    // the same way, each against what is written before the definition
    // used — MSBuild expands a property's value as it evaluates the
    // definition. As the value is assembled, each run of it carries
    // `writtenAt` — the place this level's literal text is written,
    // the element at the top, the definition below — so a moniker can
    // point at the definition that supplied its text. The walk is
    // bounded in depth (8 levels), in references (256 across the whole
    // walk) and in length (4096 characters in any one expansion): a
    // value that repeats a reference at every level multiplies its
    // size by the repetition at each step, and the depth cap alone
    // would let a small file amplify into an unbounded expansion. A
    // definition that comes back to a name already on the path is a
    // cycle and refused like a reference that never ends.
    private static Expansion Expanded(
        string value,
        Evaluation evaluation,
        IReadOnlyList<string> path,
        int depth,
        ExpansionBudget budget,
        MsBuildTargetFramework element,
        string projectPath,
        EvaluationPosition before,
        TextPlace writtenAt)
    {
        if (depth > MaxLevels)
        {
            return ExpansionRefused(string.Create(
                CultureInfo.InvariantCulture,
                $"{projectPath}: the value '{RepositoryText.Quoted(element.Value)}' at {element.Path}:{element.Line} resolves through more than {MaxLevels} levels of properties"));
        }

        StringBuilder result = new();
        List<TextSpan> spans = [];
        int written = 0;
        foreach (Match match in PropertyPattern.Matches(value))
        {
            Expansion inner = ReferenceExpanded(match.Value, match.Groups["reference"].Value, evaluation, path, depth, budget, element, projectPath, before);
            if (inner.Refusal is { } innerRefusal)
            {
                return ExpansionRefused(innerRefusal);
            }

            int runAt = result.Length;
            int runLength = match.Index - written;
            string? overLength = AppendBounded(result, value, written, runLength, inner.Value ?? string.Empty, element, projectPath);
            if (overLength is { } lengthRefusal)
            {
                return ExpansionRefused(lengthRefusal);
            }

            AddSpans(spans, runAt, runLength, writtenAt, inner);
            written = match.Index + match.Length;
        }

        int tailAt = result.Length;
        string? tail = AppendBounded(result, value, written, value.Length - written, string.Empty, element, projectPath);
        if (tail is { } tailRefusal)
        {
            return ExpansionRefused(tailRefusal);
        }

        AddSpan(spans, tailAt, value.Length - written, writtenAt);
        return Finished(result.ToString(), spans, element, projectPath);
    }

    // One `$(Name)` of a value, resolved and expanded to the text the
    // definition supplies: the reference must name a plain name the
    // two files define literally before the place it stands (the
    // refusals of `ResolveReference`), and the definition's own value
    // is expanded the same way, one level deeper, with the definition
    // as the place its literal text is written.
    private static Expansion ReferenceExpanded(
        string token,
        string name,
        Evaluation evaluation,
        IReadOnlyList<string> path,
        int depth,
        ExpansionBudget budget,
        MsBuildTargetFramework element,
        string projectPath,
        EvaluationPosition before)
    {
        string? refusal = ResolveReference(token, name, evaluation, path, budget, element, projectPath, before, out Definition? chosen);
        if (refusal is { } refused)
        {
            return ExpansionRefused(refused);
        }

        // The refusals have answered for a null choice, so the
        // second branch is the unreachable belt that carries the
        // same message from its one source.
        if (chosen is not { } used)
        {
            return ExpansionRefused(NotDefinedBefore(name, element, projectPath));
        }

        return Expanded(
            used.Property.Value,
            evaluation,
            [.. path, name],
            depth + 1,
            budget,
            element,
            projectPath,
            used.Position,
            new TextPlace(used.Property.Path, used.Property.Line));
    }

    // The spans of one append — a literal run at the place this
    // level's text is written, then the inner expansion's spans,
    // offset to where the inner value landed beside the run.
    private static void AddSpans(List<TextSpan> spans, int at, int length, TextPlace writtenAt, Expansion inner)
    {
        AddSpan(spans, at, length, writtenAt);
        int offset = at + length;
        foreach (TextSpan span in inner.Spans)
        {
            spans.Add(new TextSpan(span.Start + offset, span.Length, span.Place));
        }
    }

    // One literal run, and only one that exists: no span for the
    // text between a reference and its neighbour when there is none.
    private static void AddSpan(List<TextSpan> spans, int at, int length, TextPlace writtenAt)
    {
        if (length <= 0)
        {
            return;
        }

        spans.Add(new TextSpan(at, length, writtenAt));
    }

    // The definition one `$(Name)` resolves to, or the refusal that
    // withholds it: the name must be plain, must be defined literally by
    // one of the two files, no definition of it may be conditioned, the
    // definition used is the last one written before the place the
    // reference stands, the name must not come back to one already on
    // the path, no `Import` may be evaluated between that definition and
    // the element, and the walk must still hold a reference in its
    // budget — the count rises only for the references the walk truly
    // resolves, and one past the budget refuses the value whole.
    private static string? ResolveReference(
        string token,
        string name,
        Evaluation evaluation,
        IReadOnlyList<string> path,
        ExpansionBudget budget,
        MsBuildTargetFramework element,
        string projectPath,
        EvaluationPosition before,
        out Definition? chosen)
    {
        chosen = null;
        if (!PlainNamePattern.IsMatch(name))
        {
            return NotEvaluated(element, projectPath, token);
        }

        // MSBuild property names are case-insensitive.
        if (!evaluation.Definitions.TryGetValue(name, out List<Definition>? named))
        {
            return NotDefined(name, element, projectPath);
        }

        string? withheld = ConditionedDefinition(name, named, element, projectPath)
            ?? CycleOf(path, name, element, projectPath);
        if (withheld is not null)
        {
            return withheld;
        }

        Definition? used = LastBefore(named, before);
        if (used is null)
        {
            return NotDefinedBefore(name, element, projectPath);
        }

        string? refusal = ImportBetween(name, used, before, evaluation.Imports, element, projectPath)
            ?? OverBudget(budget, element, projectPath);
        if (refusal is not null)
        {
            return refusal;
        }

        chosen = used;
        return null;
    }

    // A conditioned — or `Choose`-selected — definition selects between
    // values, and the gate does not guess which side applies: any one
    // definition of the name, wherever it sits, withholds the name from
    // the resolution, even when a plain one comes earlier or later.
    private static string? ConditionedDefinition(string name, IReadOnlyList<Definition> named, MsBuildTargetFramework element, string projectPath)
    {
        foreach (Definition definition in named)
        {
            if (definition.Property.Conditioned)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"{projectPath}: the value '{RepositoryText.Quoted(element.Value)}' at {element.Path}:{element.Line} references $({RepositoryText.Quoted(name)}), whose definition at {definition.Property.Path}:{definition.Property.Line} carries a Condition");
            }
        }

        return null;
    }

    // The definition a reference resolves to: the last one written
    // before the place the reference stands — MSBuild evaluates in
    // order, so a definition that comes later never answers an earlier
    // reference, and the last one before it wins.
    private static Definition? LastBefore(IReadOnlyList<Definition> named, EvaluationPosition before)
    {
        for (int at = named.Count - 1; at >= 0; at--)
        {
            if (named[at].Position.CompareTo(before) < 0)
            {
                return named[at];
            }
        }

        return null;
    }

    // An `Import` that MSBuild evaluates between the definition the
    // resolution uses and the element may bring a definition of its own
    // that shadows the one the gate read — the gate does not open
    // imports — so the value is refused. An import before the
    // definition stays harmless: the definition wins over whatever it
    // brought, and so does a literal the gate reads without a reference.
    private static string? ImportBetween(
        string name,
        Definition used,
        EvaluationPosition before,
        IReadOnlyList<PositionedImport> imports,
        MsBuildTargetFramework element,
        string projectPath)
    {
        foreach (PositionedImport import in imports)
        {
            if (used.Position.CompareTo(import.Position) < 0 && import.Position.CompareTo(before) < 0)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"{projectPath}: the value '{RepositoryText.Quoted(element.Value)}' at {element.Path}:{element.Line} references $({RepositoryText.Quoted(name)}) defined at {used.Property.Path}:{used.Property.Line}, and the Import at {import.Import.Path}:{import.Import.Line} is evaluated between that definition and the element");
            }
        }

        return null;
    }

    private static string NotDefined(string name, MsBuildTargetFramework element, string projectPath)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{projectPath}: the value '{RepositoryText.Quoted(element.Value)}' at {element.Path}:{element.Line} references $({RepositoryText.Quoted(name)}), which neither file defines");
    }

    // The name is written in one of the files, but only after the
    // reference: MSBuild expands a reference against what stands before
    // it, and the gate refuses rather than read ahead.
    private static string NotDefinedBefore(string name, MsBuildTargetFramework element, string projectPath)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{projectPath}: the value '{RepositoryText.Quoted(element.Value)}' at {element.Path}:{element.Line} references $({RepositoryText.Quoted(name)}), which neither file defines before the reference");
    }

    private static string? CycleOf(IReadOnlyList<string> path, string name, MsBuildTargetFramework element, string projectPath)
    {
        // MSBuild property names are case-insensitive.
        return path.Contains(name, StringComparer.OrdinalIgnoreCase)
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{projectPath}: the value '{RepositoryText.Quoted(element.Value)}' at {element.Path}:{element.Line} resolves through a cycle of properties")
            : null;
    }

    // The budget check, in the walk's one place: the count rises only
    // for the references the walk truly resolves — after every refusal
    // has passed — and one past the budget refuses the value whole.
    private static string? OverBudget(ExpansionBudget budget, MsBuildTargetFramework element, string projectPath)
    {
        budget.References++;
        return budget.References > MaxReferences
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{projectPath}: the value '{RepositoryText.Quoted(element.Value)}' at {element.Path}:{element.Line} expands past {MaxReferences} references")
            : null;
    }

    // One literal part of the value and one inner expansion, appended
    // only while the result stays within the length the walk allows:
    // the check comes before the append, so no builder ever grows past
    // the bound, however often the levels above repeat their
    // references.
    private static string? AppendBounded(
        StringBuilder result,
        string value,
        int from,
        int length,
        string inner,
        MsBuildTargetFramework element,
        string projectPath)
    {
        if (result.Length + length + inner.Length > MaxExpandedLength)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{projectPath}: the value '{RepositoryText.Quoted(element.Value)}' at {element.Path}:{element.Line} expands past {MaxExpandedLength} characters");
        }

        _ = result.Append(value, from, length).Append(inner);
        return null;
    }

    // The expanded value, checked for what the walk could not replace
    // (`UnevaluatedTokens`): the tokens are not monikers, and the
    // expansion is refused whole — a framework guessed from what did
    // replace is not the repository's declaration. What passes keeps
    // the spans its text was assembled at.
    private static Expansion Finished(string expanded, List<TextSpan> spans, MsBuildTargetFramework element, string projectPath)
    {
        foreach (string token in _unevaluatedTokens)
        {
            if (expanded.Contains(token, StringComparison.Ordinal))
            {
                return ExpansionRefused(NotEvaluated(element, projectPath, token));
            }
        }

        return new(expanded, Refusal: null, spans);
    }

    private static string NotEvaluated(MsBuildTargetFramework element, string projectPath, string token)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{projectPath}: the value '{RepositoryText.Quoted(element.Value)}' at {element.Path}:{element.Line} uses '{RepositoryText.Quoted(token)}', which the gate does not evaluate");
    }

    // The elements of the chain and the project in MSBuild's
    // evaluation order: the flattened props first (it is imported
    // before the project's own groups), the project last.
    private static IEnumerable<MsBuildTargetFramework> Elements(MsBuildDocument? props, MsBuildDocument project)
    {
        if (props is not null)
        {
            foreach (MsBuildTargetFramework element in props.TargetFrameworks)
            {
                yield return element;
            }
        }

        foreach (MsBuildTargetFramework element in project.TargetFrameworks)
        {
            yield return element;
        }
    }

    // The literals are named: the two `null`s of the pair would otherwise
    // read as values that were decided, not as the absence each stands
    // for.
    private static Expansion ExpansionRefused(string refusal)
        => new(Value: null, Refusal: refusal, Spans: []);

    // One place in the evaluation: which of the two sides — the
    // flattened props chain or the project — and where in it: the
    // order the reader closed the elements of that side, which within
    // one file is the document order MSBuild evaluates, and which the
    // chain walk splices into one such order over the files it follows
    // (issue #966). A place MSBuild reaches later compares greater, so
    // a definition, an `Import` and the element itself line up on one
    // line. A struct of the two numbers with the whole comparison set
    // around `CompareTo` — equal places are equal values, for the two
    // numbers are all a position is.
    private readonly struct EvaluationPosition(int rank, int order)
        : IComparable<EvaluationPosition>, IEquatable<EvaluationPosition>
    {
        public int Rank { get; } = rank;

        public int Order { get; } = order;

        public int CompareTo(EvaluationPosition other)
            => Rank != other.Rank ? Rank.CompareTo(other.Rank) : Order.CompareTo(other.Order);

        public bool Equals(EvaluationPosition other)
            => CompareTo(other) is 0;

        public override bool Equals([NotNullWhen(true)] object? obj)
            => obj is EvaluationPosition other && CompareTo(other) is 0;

        public override int GetHashCode()
            => HashCode.Combine(Rank, Order);

        public static bool operator <(EvaluationPosition left, EvaluationPosition right)
            => left.CompareTo(right) < 0;

        public static bool operator >(EvaluationPosition left, EvaluationPosition right)
            => left.CompareTo(right) > 0;

        public static bool operator <=(EvaluationPosition left, EvaluationPosition right)
            => left.CompareTo(right) <= 0;

        public static bool operator >=(EvaluationPosition left, EvaluationPosition right)
            => left.CompareTo(right) >= 0;

        public static bool operator ==(EvaluationPosition left, EvaluationPosition right)
            => left.CompareTo(right) is 0;

        public static bool operator !=(EvaluationPosition left, EvaluationPosition right)
            => left.CompareTo(right) is not 0;
    }

    // One property definition at its place in the evaluation.
    private sealed record Definition(MsBuildProperty Property, EvaluationPosition Position);

    // One `Import` at its place in the evaluation.
    private sealed record PositionedImport(MsBuildImport Import, EvaluationPosition Position);

    // The whole evaluation the walk of one value steps through: the
    // definitions both files make, each name's in evaluation order, and
    // the imports of both files at theirs. One is built per resolution;
    // no state outlives it.
    private sealed class Evaluation(
        IReadOnlyDictionary<string, List<Definition>> definitions,
        IReadOnlyList<PositionedImport> imports)
    {
        public IReadOnlyDictionary<string, List<Definition>> Definitions => definitions;

        public IReadOnlyList<PositionedImport> Imports => imports;
    }

    // The budget one whole walk shares: every level of the recursion
    // counts its resolved references out of the same tally, so a value
    // that repeats a reference at every level spends the budget instead
    // of multiplying the work. One is created per walk; no state
    // outlives it.
    private sealed class ExpansionBudget
    {
        public int References;
    }

    // One step of the resolution: the value it produced, or the refusal
    // that withheld it — and, when it produced one, the spans of that
    // text, each at the place the text is written, measured from the
    // start of the value.
    private readonly record struct Expansion(string? Value, string? Refusal, IReadOnlyList<TextSpan> Spans);

    // Where a piece of the expanded text is written (plan ruling
    // "Where a SYV0022 finding points"): the file and the line of the
    // element for its own literals, of the definition that supplied
    // a reference's text. A struct, because it is a coordinate the
    // walk hands around.
    private readonly record struct TextPlace(string Path, int Line);

    // One run of the expanded text: where it starts in the value, how
    // long it is, and the place its text is written.
    private readonly record struct TextSpan(int Start, int Length, TextPlace Place);

    // `$(` ... `)`: the reference the resolver must resolve or refuse.
    // Linear, but the timeout stays as the belt the mirror's patterns
    // carry.
    [GeneratedRegex(@"\$\((?<reference>[^)]*)\)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PropertyPattern { get; }

    // A plain property name — letters, digits, underscore, dot, hyphen —
    // and nothing else: anything richer inside `$(` ... `)` (a property
    // function, a nested reference) is not a name the files can define
    // and is refused.
    [GeneratedRegex(@"^[A-Za-z0-9_.-]+\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PlainNamePattern { get; }
}
