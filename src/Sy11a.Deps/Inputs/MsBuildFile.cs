using System.Text;
using System.Xml;

namespace Sy11a.Deps.Inputs;

// Reads one project or props file's text into an `MsBuildDocument`
// (case 0011 R-001): the text comes from the caller — later a git
// object — no file is opened and no process started here. The
// collection is lenient on names and strict on place: a
// `TargetFramework` element or a property definition counts only
// where MSBuild evaluates it, in a `PropertyGroup` of the `Project`
// itself — a `Choose` branch of one included — and the same names
// anywhere else, under a `Target`, in an item's metadata, in a
// `ProjectExtensions`, are collected as strays the resolver refuses,
// not silently dropped. The import has its own place rule: an
// `Import` under a `Choose` branch — a `When`, an `Otherwise`, or the
// `Choose` itself, where `When` and `Otherwise` take only
// `Choose`/`ItemGroup`/`PropertyGroup` children — is an evaluation
// error (MSB4067) and the file never evaluates, so it is collected as
// `MsBuildInvalidPlaceImport` and both walks refuse it by name,
// never folded (review #1090, M1). A definition of a watched name — one that
// overrides the moniker or moves the build files MSBuild imports
// (`IsWatchedProperty`) — is collected from every position the same
// way, evaluated or not, for the resolver to refuse wherever it sits
// (review 1.4, item 1). The one exception is an inline task's
// parameter (issue #971): an element of a `ParameterGroup` child of a
// `UsingTask` is a declaration, not a definition — it names what the
// task's code receives and writes no MSBuild property, evaluated or
// not — so it is collected as nothing, whatever its name.
// The in-Target text the #993 contract (review
// 2026-10-30: allowlist, fail closed) is collected from is three
// kinds, each its own stray list for the walks to judge: the CROSSING
// TASK — any element inside a `Target`, any name, any case, any
// namespace prefix, that carries a `Projects` attribute — collected
// whatever its lists say, with the raw text of its `Projects` and of
// the four property lists the contract judges and the two shape flags
// (a `TargetAndPropertyListSeparators` attribute, a parameter claimed
// under two spellings), for `CrossProjectWriteRules` to clear or
// refuse; the ITEM METADATA the .NET 10 `MSBuild` task binds from
// each item of its `Projects` list (R-d: `Properties`,
// `AdditionalProperties`, `UndefineProperties`, `SetTargetFramework`,
// `GlobalPropertiesToRemove`, `SetConfiguration`, `SetPlatform`, as
// an attribute or a child element, on
// any item — inside a `Target` or in a top-level `ItemGroup` or
// `ItemDefinitionGroup`, `ProjectReference` included) whenever a name
// it carries sits outside the allowlist `{Configuration, Platform}` —
// a framework name included, for the equal-moniker exemption answers
// a task's lists, not an item's — or its raw value carries an
// expansion token, `$(`, `@(` or `%(` (review 1059, A: MSBuild
// expands before the task splits the list, so the name before `=` is
// not the only one the value writes); and the R-f pair — an `Exec`
// inside
// a `Target` whose `Command` names a build (`TargetFramework`, `
// -f `, `--framework`, `dotnet build`, `dotnet msbuild`, `msbuild`)
// or carries an expansion token the executed command slips under, the
// task's own name matched the way MSBuild resolves task names —
// ignoring case, by the last segment of a dotted name (review 1059,
// C) — and a `UsingTask` that carries a `TaskFactory` whose body — the
// element's whole text, the `<Code>` included — names one of the
// escape tokens (`BuildProjectFile`, `BuildProjectFilesInParallel`,
// `TargetFramework`, `TargetFrameworks`), or under which a `Code`
// element carries a `Source` attribute — the body then in the
// external file the attribute names, where the scan sees nothing
// (review 1059, minor) — wherever it sits. The SDK
// names the file declares are collected too, for the resolver's
// allowlist. XML that is not readable is `SafeXml`'s
// `TfmUnreadableException`, naming this file's label.
internal static class MsBuildFile
{
    // The import-hook properties (review 2026-10-27, the
    // six hooks of review 1059 E): a definition of one, in the project
    // or the props, moves or removes a build file MSBuild imports
    // around the project — the four custom hooks name props and
    // targets files the gate never reads, the `Microsoft.Common` pair
    // beside the `Directory.Build` pair, the three path properties
    // point the `Directory.Build` and packages imports at other files,
    // the extensions path and its base move the `obj/` imports, and
    // the five switches turn imports off — the `Directory.Build` and
    // packages three the gate reads beside the two extension switches,
    // `ImportProjectExtensionProps` (Microsoft.Common.props:74) and
    // `ImportProjectExtensionTargets` (Microsoft.Common.targets:42),
    // which drop the `obj/` files the gate itself ranks — so a
    // definition of one is collected wherever it is written, and the
    // resolver's two refusals — the evaluated list, the stray list —
    // each name the first of theirs. MSBuild property names are
    // case-insensitive, and the match follows them.
    private static readonly string[] _importHookProperties =
    [
        "CustomBeforeMicrosoftCommonProps",
        "CustomAfterMicrosoftCommonProps",
        "CustomBeforeMicrosoftCommonTargets",
        "CustomAfterMicrosoftCommonTargets",
        "CustomBeforeDirectoryBuildProps",
        "CustomAfterDirectoryBuildProps",
        "CustomBeforeDirectoryBuildTargets",
        "CustomAfterDirectoryBuildTargets",
        "DirectoryBuildPropsPath",
        "DirectoryBuildTargetsPath",
        "DirectoryPackagesPropsPath",
        "MSBuildProjectExtensionsPath",
        "BaseIntermediateOutputPath",
        "ImportDirectoryBuildProps",
        "ImportDirectoryBuildTargets",
        "ImportDirectoryPackagesProps",
        "ImportProjectExtensionProps",
        "ImportProjectExtensionTargets",
    ];

    // The item metadata names the .NET 10 `MSBuild` task reads from
    // each item of its `Projects` list (issue #993, R-d of the ruling
    // 2026-10-30, review 1059 G4): a name/value pair list or a name
    // list the task binds BESIDE its own parameters, so an item that
    // carries one may write the child's properties whatever the call's
    // own lists say. `SetConfiguration` and `SetPlatform` ride the
    // SDK's own reference resolution the same way, and with
    // `SkipGetTargetFrameworkProperties="true"` there is no
    // negotiation, so a `SetConfiguration` carrying a framework pair
    // writes it straight into the child. MSBuild matches metadata
    // names ignoring case, and so does this.
    private static readonly string[] _listMetadataNames =
    [
        "Properties",
        "AdditionalProperties",
        "UndefineProperties",
        "SetTargetFramework",
        "GlobalPropertiesToRemove",
        "SetConfiguration",
        "SetPlatform",
    ];

    // What an `Exec` command may not name (issue #993, R-f): the
    // moniker's own spellings and the switches and drivers that take a
    // `-p:` the gate never sees. Matched ignoring case, anywhere in
    // the raw `Command` text.
    private static readonly string[] _execTokens =
    [
        "TargetFramework",
        " -f ",
        "--framework",
        "dotnet build",
        "dotnet msbuild",
        "msbuild",
    ];

    // What a `UsingTask` body may not name (issue #993, R-f, narrowed
    // by ruling 2): the tokens a cross-project build escape spells —
    // `BuildEngine.BuildProjectFile` and its parallel twin, and the
    // moniker's own spellings the body may write into a child build.
    // Matched ignoring case, anywhere in the element's whole text, the
    // `<Code>` included; a body naming none of them is the stated
    // boundary of a static reader (`CrossProjectWriteRules`), not a
    // refusal.
    private static readonly string[] _codeTaskTokens =
    [
        "BuildProjectFile",
        "BuildProjectFilesInParallel",
        "TargetFramework",
        "TargetFrameworks",
    ];

    public static MsBuildDocument Read(string path, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Collector collector = new(path);
        SafeXml.Read(text, path, reader => collector.OnNode(reader));
        return new MsBuildDocument(
            collector.TargetFrameworks,
            collector.StrayTargetFrameworks,
            collector.Properties,
            collector.StrayProperties,
            collector.Imports,
            collector.InvalidPlaceImports,
            collector.Sdks,
            collector.CrossProjectWrites,
            collector.TargetProperties,
            collector.StrayItemMetadata,
            collector.CodeTasks,
            collector.Execs);
    }

    // Whether a property name says what the build targets in another way
    // than the two elements the gate reads (review 1.4, item 1): every
    // other name that starts with `TargetFramework` —
    // `TargetFrameworkIdentifier`, `TargetFrameworkVersion`,
    // `TargetFrameworkMoniker`, `TargetFrameworkProfile`, ... — for the
    // SDK infers them from `TargetFramework` only when they are empty,
    // and since .NET 5 a `TargetFramework` may be any alias, so a
    // project that sets one builds what it says and not what the
    // moniker says. MSBuild property names are case-insensitive, and
    // the check is on the whole name: `TargetFrameworks` contains
    // `TargetFramework`, but both spellings are the gate's own.
    internal static bool OverridesMoniker(string name)
    {
        return name.StartsWith("TargetFramework", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(name, "TargetFramework", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(name, "TargetFrameworks", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsImportHook(string name)
    {
        foreach (string hook in _importHookProperties)
        {
            // MSBuild property names are case-insensitive.
            if (string.Equals(hook, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // Whether a definition of the name is refused wherever it sits: a
    // name that overrides the moniker or moves the build files MSBuild
    // imports is never the gate's to judge by place — under a `Target`
    // it is set at execution time, where it feeds reference resolution,
    // and in metadata or a `ProjectExtensions` it is the same name
    // written — so the reader collects it from every position and the
    // resolver refuses it on sight.
    internal static bool IsWatchedProperty(string name)
        => OverridesMoniker(name) || IsImportHook(name);

    // Walks the reader's nodes with a stack that mirrors the open
    // elements: text between an element's start and end accumulates in
    // that element's buffer, and an element that closes rolls its buffer
    // into its parent's, so a property's raw value is the literal text of
    // its whole content. The reader is never advanced here — `SafeXml`
    // owns the walk — so its depth limit sees every node this reads.
    private sealed class Collector(string path)
    {
        private readonly Stack<Element> _open = new();

        // The place of one element in the file's evaluation order: it
        // rises with every element that closes, which within one file is
        // the document order MSBuild evaluates.
        private int _order;

        public List<MsBuildTargetFramework> TargetFrameworks { get; } = [];

        // `TargetFramework`/`TargetFrameworks` elements outside the
        // property groups MSBuild evaluates: the resolver refuses each
        // one, so the reader keeps it instead of judging it away. Each
        // carries whether it sits inside a `Target`/`UsingTask` subtree
        // (issue #971), for the evaluated-files walk to not count such
        // a stray a mention.
        public List<MsBuildTargetFramework> StrayTargetFrameworks { get; } = [];

        // Every property definition from an evaluated `PropertyGroup`
        // position, in file order, the conditioned ones included — the
        // resolver refuses those by name instead of the reader dropping
        // them here.
        public List<MsBuildProperty> Properties { get; } = [];

        // Definitions of the watched names (`IsWatchedProperty`) outside
        // the property groups MSBuild evaluates — under a `Target`, in
        // an item's metadata, in a `ProjectExtensions`: the resolver
        // refuses each one on sight, so the reader keeps it instead of
        // judging the place away (review 1.4, item 1).
        public List<MsBuildProperty> StrayProperties { get; } = [];

        public List<MsBuildImport> Imports { get; } = [];

        // `Import` elements whose ancestry runs through a `Choose`
        // branch — a `When`, an `Otherwise`, or the `Choose` itself
        // (review #1090, M1): `When` and `Otherwise` take only
        // `Choose`, `ItemGroup` and `PropertyGroup` as children, so an
        // `Import` there is an evaluation error (MSB4067) and the file
        // never evaluates. The place is refused, not folded: the
        // element's condition is collected as nothing — there is no
        // condition MSBuild would read — and both walks that consume
        // the document refuse the finding by name
        // (`MsBuildInvalidPlaceImport.Refusal`), the same
        // judge-nowhere-drop-nothing rule the strays follow.
        public List<MsBuildInvalidPlaceImport> InvalidPlaceImports { get; } = [];

        // Every SDK name the file declares, in document order: the
        // resolver refuses each name its allowlist does not carry.
        public List<MsBuildSdk> Sdks { get; } = [];

        // The crossing tasks inside `Target` subtrees (issue #993,
        // ruling 2026-10-30): any element that carries a `Projects`
        // attribute, whatever its lists say, each with the raw text the
        // allowlist contract judges — for the walks to clear or refuse.
        public List<MsBuildCrossProjectWrite> CrossProjectWrites { get; } = [];

        // Property definitions from inside `Target` subtrees,
        // whatever their names (review r40, M2): MSBuild evaluates an
        // in-target group at execution time — the same pass the
        // write's own task runs in — so a `$(Name)` any file of the
        // contract's set defines there expands to something the gate
        // cannot read, and the contract refuses such a name. The task
        // `Output` whose `PropertyName` names one joins the same list
        // (ruling 3): the task writes it in the same pass. The list
        // is a lookup only: no order the flatten must keep, no refusal
        // of its own.
        public List<MsBuildProperty> TargetProperties { get; } = [];

        // The item metadata that names a property outside the
        // cross-project allowlist (issue #993, R-d): an attribute or a
        // child element of any item, the place kept for the refusal's
        // message. A list of `MsBuildProperty`, for the flatten orders
        // it beside the other strays.
        public List<MsBuildProperty> StrayItemMetadata { get; } = [];

        // The `UsingTask` elements that carry a `TaskFactory` and
        // whose body names an escape token (issue #993, R-f, narrowed
        // by ruling 2): inline code tasks the gate reads as text at
        // most, refused wherever they sit.
        public List<MsBuildCodeTask> CodeTasks { get; } = [];

        // The `Exec` commands inside `Target` subtrees that name a
        // build (issue #993, R-f), refused wherever they sit.
        public List<MsBuildExec> Execs { get; } = [];

        // The scratch of the attribute scan: one list of the
        // element's non-`xmlns` attributes, cleared per element and
        // classified by the builders below — reused, for no parse of
        // a bounded file needs a list per element.
        private readonly List<(string Local, string Value)> _attributes = [];

        public void OnNode(XmlReader reader)
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    {
                        Started(reader);
                        break;
                    }

                case XmlNodeType.EndElement:
                    {
                        Closed(_open.Pop());
                        break;
                    }

                case XmlNodeType.Text or XmlNodeType.CDATA:
                    {
                        _open.Peek().Text.Append(reader.Value);
                        break;
                    }
            }
        }

        private void Started(XmlReader reader)
        {
            // The one attribute scan every element's collections read
            // from: the reader stands at the element's start tag, the
            // scan moves it over the attributes and back, so every
            // later read — the element's own and its children's —
            // starts from the tag. The scan knows the element's place
            // before it moves: whether it sits inside a `Target`
            // subtree (the crossing task, the `Exec`) and whether it is
            // an item of an `ItemGroup` or an `ItemDefinitionGroup`
            // (the R-d metadata), both read from the parent the stack
            // already carries.
            Element? parent = _open.Count is 0 ? null : _open.Peek();
            bool insideTarget = parent is { CarriesTarget: true };
            bool item = parent is { Name: "ItemGroup" or "ItemDefinitionGroup" };
            Scan scan = ScanAttributesOf(reader, reader.LocalName, insideTarget, item);
            Element element = new(reader.LocalName, LineOf(reader), scan, parent);
            CollectSdks(element, scan);
            if (reader.IsEmptyElement)
            {
                // An empty element reports no EndElement, so it is
                // complete at its start.
                Closed(element);
                return;
            }

            _open.Push(element);
        }

        // The one scan of one element's attributes (issue #993, ruling
        // 2026-10-30): the raw pairs are taken in one pass — a
        // namespace declaration is no parameter and no metadata,
        // whatever its name, so the `xmlns` ones are skipped on the
        // take (review r40, M4) — and classified by the builders below:
        // the structural names ordinally, as the reader always read
        // them; the crossing task's parameters only inside a `Target`,
        // matched ignoring case, for MSBuild matches task parameters
        // that way; the seven R-d metadata names on an item, an
        // `Exec`'s `Command` and a `UsingTask`'s `TaskFactory` and
        // `TaskName` the same way.
        private Scan ScanAttributesOf(XmlReader reader, string name, bool insideTarget, bool item)
        {
            _attributes.Clear();
            for (bool more = reader.MoveToFirstAttribute(); more; more = reader.MoveToNextAttribute())
            {
                if (!reader.NamespaceURI.Equals("http://www.w3.org/2000/xmlns/", StringComparison.Ordinal))
                {
                    _attributes.Add((reader.LocalName, reader.Value));
                }
            }

            _ = reader.MoveToElement();
            (string? condition, string? project, string? sdk, string? sdkName, string? source) = StructuralAttributesOf(_attributes);
            (string? command, string? taskFactory, string? taskName, string? propertyName, string? taskParameter) = NamedAttributesOf(_attributes);
            return new Scan(
                condition,
                project,
                sdk,
                sdkName,
                source,
                insideTarget ? TaskWriteOf(_attributes) : null,
                IsExecName(name) ? command : null,
                name is "UsingTask" ? taskFactory : null,
                name is "UsingTask" ? taskName : null,
                name is "Output" ? propertyName : null,
                name is "Output" ? taskParameter : null,
                item ? MetadataOf(_attributes) : null);
        }

        // The structural attributes the reader always read, matched
        // ordinally: the raw `Condition` and `Project` values as
        // written (null when absent), the `Sdk` attribute an `Import`
        // or the root `Project` carries, the `Name` an `Sdk` element
        // declares, and the `Source` attribute a task body's `Code`
        // element names its external file by (review 1059, minor) —
        // the one attribute whose mere presence the reader keeps.
        // `Source` is the one non-ordinal read here, matched ignoring
        // case on every element: the `Code` element it belongs to is
        // matched ignoring case too (`IsExternalCode`, the fail-closed
        // side), and an ordinal attribute read beside that wider name
        // match would let a `source=`-spelled body live in the
        // external file the scan sees nothing of. The first spelling
        // of each wins.
        private static (string? Condition, string? Project, string? Sdk, string? SdkName, string? Source) StructuralAttributesOf(IReadOnlyList<(string Local, string Value)> attributes)
        {
            string? condition = null;
            string? project = null;
            string? sdk = null;
            string? sdkName = null;
            string? source = null;
            foreach ((string local, string value) in attributes)
            {
                if (string.Equals(local, "Condition", StringComparison.Ordinal))
                {
                    condition ??= value;
                }
                else if (string.Equals(local, "Project", StringComparison.Ordinal))
                {
                    project ??= value;
                }
                else if (string.Equals(local, "Sdk", StringComparison.Ordinal))
                {
                    sdk ??= value;
                }
                else if (string.Equals(local, "Name", StringComparison.Ordinal))
                {
                    sdkName ??= value;
                }
                else if (string.Equals(local, "Source", StringComparison.OrdinalIgnoreCase))
                {
                    source ??= value;
                }
            }

            return (condition, project, sdk, sdkName, source);
        }

        // The parameters of one crossing task call (issue #993, ruling
        // 2026-10-30), read ignoring case, for MSBuild matches task
        // parameters that way: the raw `Projects` value, the raw text
        // of the four property lists the contract judges, and the two
        // shape flags it refuses on — a `TargetAndPropertyListSeparators`
        // attribute, and a parameter claimed under two spellings —
        // `Projects` beside `PROJECTS` — whose binding MSBuild does not
        // establish (review r40, M4). Null when the element carries no
        // parameter of the seven.
        private static TaskWrite? TaskWriteOf(IReadOnlyList<(string Local, string Value)> attributes)
        {
            string? projects = null;
            string? properties = null;
            string? additionalProperties = null;
            string? removeProperties = null;
            string? globalPropertiesToRemove = null;
            bool separators = false;
            bool duplicate = false;
            bool parameter = false;
            foreach ((string local, string value) in attributes)
            {
                if (string.Equals(local, "Projects", StringComparison.OrdinalIgnoreCase))
                {
                    duplicate |= projects is not null;
                    projects ??= value;
                    parameter = true;
                }
                else if (string.Equals(local, "Properties", StringComparison.OrdinalIgnoreCase))
                {
                    duplicate |= properties is not null;
                    properties ??= value;
                    parameter = true;
                }
                else if (string.Equals(local, "AdditionalProperties", StringComparison.OrdinalIgnoreCase))
                {
                    duplicate |= additionalProperties is not null;
                    additionalProperties ??= value;
                    parameter = true;
                }
                else if (string.Equals(local, "RemoveProperties", StringComparison.OrdinalIgnoreCase))
                {
                    duplicate |= removeProperties is not null;
                    removeProperties ??= value;
                    parameter = true;
                }
                else if (string.Equals(local, "GlobalPropertiesToRemove", StringComparison.OrdinalIgnoreCase))
                {
                    duplicate |= globalPropertiesToRemove is not null;
                    globalPropertiesToRemove ??= value;
                    parameter = true;
                }
                else if (string.Equals(local, "TargetAndPropertyListSeparators", StringComparison.OrdinalIgnoreCase))
                {
                    duplicate |= separators;
                    separators = true;
                    parameter = true;
                }
            }

            return parameter
                ? new TaskWrite(projects, properties, additionalProperties, removeProperties, globalPropertiesToRemove, separators, duplicate)
                : null;
        }

        // The R-d metadata attributes of one item: each of the seven
        // names the .NET 10 `MSBuild` task binds from the items of its
        // `Projects` list, with its raw text, in document order. Null
        // when the item carries none.
        private static List<(string Name, string Value)>? MetadataOf(IReadOnlyList<(string Local, string Value)> attributes)
        {
            List<(string Name, string Value)>? metadata = null;
            foreach ((string local, string value) in attributes)
            {
                if (IsListMetadata(local))
                {
                    (metadata ??= []).Add((local, value));
                }
            }

            return metadata;
        }

        // The attributes the element's own name decides, read ignoring
        // case: an `Exec`'s `Command`, a `UsingTask`'s `TaskFactory`
        // and `TaskName`, and a task `Output`'s `PropertyName` and
        // `TaskParameter` (ruling 3) — the caller keeps the ones the
        // element's own name admits.
        private static (string? Command, string? TaskFactory, string? TaskName, string? PropertyName, string? TaskParameter) NamedAttributesOf(IReadOnlyList<(string Local, string Value)> attributes)
        {
            string? command = null;
            string? taskFactory = null;
            string? taskName = null;
            string? propertyName = null;
            string? taskParameter = null;
            foreach ((string local, string value) in attributes)
            {
                if (string.Equals(local, "Command", StringComparison.OrdinalIgnoreCase))
                {
                    command ??= value;
                }
                else if (string.Equals(local, "TaskFactory", StringComparison.OrdinalIgnoreCase))
                {
                    taskFactory ??= value;
                }
                else if (string.Equals(local, "TaskName", StringComparison.OrdinalIgnoreCase))
                {
                    taskName ??= value;
                }
                else if (string.Equals(local, "PropertyName", StringComparison.OrdinalIgnoreCase))
                {
                    propertyName ??= value;
                }
                else if (string.Equals(local, "TaskParameter", StringComparison.OrdinalIgnoreCase))
                {
                    taskParameter ??= value;
                }
            }

            return (command, taskFactory, taskName, propertyName, taskParameter);
        }

        // The SDK names one element declares (review
        // 2026-10-27): the root `Project`'s own `Sdk` attribute —
        // several separated by `;`, each with an optional `/version`
        // suffix — an `Sdk` element's `Name`, and an `Import`'s `Sdk`.
        // The element forms are collected wherever they sit, for the
        // SDK's props and targets are imports the gate does not open
        // wherever they come from; the attribute only on the root,
        // which is the only `Project` MSBuild reads it from.
        private void CollectSdks(Element element, Scan scan)
        {
            if (element.Name is "Project" && element.Parent is null)
            {
                foreach (string name in (scan.Sdk ?? string.Empty).Split(';'))
                {
                    AddSdk(name, element);
                }
            }
            else if (element.Name is "Sdk")
            {
                AddSdk(scan.SdkName, element);
            }
            else if (element.Name is "Import")
            {
                AddSdk(scan.Sdk, element);
            }
        }

        // One SDK name at its place, its optional `/version` suffix
        // stripped — the allowlist carries the bare names. An empty
        // name names no SDK and imports nothing, so it is skipped; a
        // padded one is kept as written, for MSBuild resolves it as it
        // stands and fails on it, and so does the allowlist.
        private void AddSdk(string? name, Element element)
        {
            if (string.IsNullOrEmpty(name))
            {
                return;
            }

            int slash = name.IndexOf('/', StringComparison.Ordinal);
            string bare = slash < 0 ? name : name[..slash];
            if (bare.Length is 0)
            {
                return;
            }

            Sdks.Add(new MsBuildSdk(bare, path, element.Line));
        }

        // One import at its close (issues #1066 and #1067): the
        // invalid place first — an ancestry through a `Choose` branch
        // errors in MSBuild (MSB4067), so it is collected as the
        // invalid place the walks refuse, never folded — then the
        // place's own `Condition` and an enclosing `ImportGroup`'s
        // folded into the one text the recognizers judge.
        private void CollectImport(Element element)
        {
            if (element.InvalidImportPlace() is { } place)
            {
                InvalidPlaceImports.Add(new MsBuildInvalidPlaceImport(path, element.Line, place));
                return;
            }

            (string? joined, IReadOnlyList<string> parts) = element.FoldedImportCondition();
            Imports.Add(new MsBuildImport(
                path,
                element.Line,
                _order,
                element.Project,
                joined is not null,
                joined,
                parts,
                element.HasSdk));
        }

        private void Closed(Element element)
        {
            _order++;
            _ = element.Parent?.Text.Append(element.Text);
            MarkExternalCode(element);
            // The import's place (#1066 and #1067, review #1090 M1):
            // an ancestry through a `Choose` branch is no import place
            // MSBuild reads — the element errors there (MSB4067) — so
            // it is collected as the invalid place the walks refuse,
            // never folded. Everywhere else the element's own
            // `Condition` and an enclosing `ImportGroup`'s `Condition`
            // are the conditions MSBuild reads with the import, and
            // both the flag and the text are computed from where the
            // element sits, the same fold the property side does with
            // its flag (`Property` below), and the recognizers need no
            // ancestry walk of their own. The flag is taken from the
            // fold itself, so `Conditioned` and a non-null text stand
            // or fall together — a conditioned place always folds to
            // the text of its conditions, an unconditioned one to
            // null.
            if (element.Name is "Import")
            {
                CollectImport(element);
                return;
            }

            CollectMetadataStrays(element);
            CollectWrite(element);
            CollectExec(element);
            CollectCodeTask(element);
            CollectTaskOutput(element);

            // An inline task's parameter declares what the task's code
            // receives; it defines no property and no framework, so the
            // sweep below collects it as nothing — the one skip covers a
            // parameter named `TargetFramework` as much as one named
            // `BaseIntermediateOutputPath` (issue #971).
            if (element.IsInlineTaskParameter())
            {
                return;
            }

            if (IsFrameworkName(element.Name))
            {
                CollectFramework(element);
            }
            else
            {
                CollectProperty(element);
            }
        }

        // The item metadata that names a property outside the
        // cross-project allowlist (issue #993, R-d): the two forms
        // MSBuild binds — an attribute on the item and a child element
        // of it — on any item, an `ItemGroup`'s or an
        // `ItemDefinitionGroup`'s, inside a `Target` or at the top
        // level, `ProjectReference` included. A value whose every name
        // is `Configuration` or `Platform` and that carries no
        // expansion token names nothing the contract refuses and is
        // not collected; any other name — a framework
        // spelling included, for the equal-moniker exemption answers a
        // task's lists, not an item's; a shape the gate cannot read,
        // an expansion token or an escaped name, for it is not on the
        // allowlist either — is kept as the stray the walks refuse,
        // with the metadata's own name and the item's place.
        private void CollectMetadataStrays(Element element)
        {
            if (element.Parent is { IsItem: true } && IsListMetadata(element.Name))
            {
                AddMetadataStray(element.Name, element.Text.ToString(), element);
            }

            CollectAttributeStrays(element);
        }

        // The attribute form of the R-d metadata: each of the seven
        // names the item carries as an attribute, judged one by one.
        private void CollectAttributeStrays(Element element)
        {
            if (element.Metadata is not { } attributes)
            {
                return;
            }

            foreach ((string metadataName, string value) in attributes)
            {
                AddMetadataStray(metadataName, value, element);
            }
        }

        private void AddMetadataStray(string name, string value, Element element)
        {
            // The value is scanned whole beside its names (review
            // 1059, A): an expansion token — `$(`, `@(`, `%(` — means
            // MSBuild expands it before the task splits the list on
            // `;`, so the name before `=` is not the only one the
            // metadata writes, and the raw value refuses.
            if (!NamesOutsideAllowlist(value) && !CarriesExpansion(value))
            {
                return;
            }

            StrayItemMetadata.Add(new MsBuildProperty(
                name,
                value,
                path,
                element.Line,
                element.Conditioned || element.InConditionedGroup(),
                _order));
        }

        // One crossing task (issue #993, ruling 2026-10-30): any
        // element inside a `Target` that carries a `Projects`
        // attribute, whatever its name and whatever its lists say —
        // the shape enumerations of the earlier rounds are superseded,
        // and the allowlist contract judges the raw text carried here.
        // The moniker the equal-moniker arm reads — the value of the
        // last framework pair of `Properties` — is null when the gate
        // cannot read it literally (review r40, M1 and M4): a
        // parameter claimed under two spellings, or a setting list
        // that carries an expansion token, for MSBuild expands the
        // tokens before the task parses the list.
        private void CollectWrite(Element element)
        {
            if (element.Task is not { } write || write.Projects is null || !element.UnderTarget())
            {
                return;
            }

            CrossProjectWrites.Add(new MsBuildCrossProjectWrite(
                element.Name,
                WrittenMoniker(write),
                write.Projects,
                path,
                element.Line,
                _order,
                write.Properties,
                write.AdditionalProperties,
                write.RemoveProperties,
                write.GlobalPropertiesToRemove,
                write.Separators,
                write.DuplicateParameters));
        }

        // One `Exec` inside a `Target` whose `Command` names a build
        // (issue #993, R-f): a command line the gate reads as text may
        // carry a `-p:` switch the gate never sees, so the first token
        // of the list refuses it wherever it sits. The task's name is
        // matched the way MSBuild resolves task names — ignoring case,
        // and by the last segment of a dotted name (`IsExecName`). A
        // `Command` that
        // carries an expansion token — `$(`, `@(`, `%(` — is collected
        // beside it (review r45, M1), the belt every other arm has:
        // MSBuild expands the tokens in task attributes before the
        // process runs, so the executed command is not the text the
        // gate reads, and a plain top-level `<Cmd>dotnet build
        // …</Cmd>` reached through `Command="$(Cmd)"` would execute a
        // child build the arm never sees.
        private void CollectExec(Element element)
        {
            if (!IsExecName(element.Name)
                || !element.UnderTarget()
                || element.Command is not { } command
                || !(NamesBuild(command) || CarriesExpansion(command) || CrossProjectWriteRules.CarriesEscape(command)))
            {
                return;
            }

            Execs.Add(new MsBuildExec(command, path, element.Line, _order));
        }

        // Whether an element's name is the `Exec` task's (issue #993,
        // R-f, review 1059 C): MSBuild resolves task names ignoring
        // case and by partial name, so `<exec>` and a dotted
        // `<Microsoft.Build.Tasks.Exec>` both run — the match takes the
        // name's last segment ignoring case, the widening the
        // crossing-task arm's any-name shape already covers. The
        // structural elements beside it (`UsingTask`, `Target`,
        // `Output`, `PropertyName=`) stay ordinal: MSBuild errors on
        // their other spellings (MSB4067, MSB4066).
        private static bool IsExecName(string name)
        {
            int at = name.LastIndexOf('.', StringComparison.Ordinal);
            return name[(at + 1)..].Equals("Exec", StringComparison.OrdinalIgnoreCase);
        }

        // Whether a command names what the R-f list refuses: the
        // moniker's own spellings, the framework switches and the
        // build drivers, matched ignoring case anywhere in the raw
        // text.
        private static bool NamesBuild(string command)
        {
            foreach (string token in _execTokens)
            {
                if (command.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        // One `UsingTask` that carries a `TaskFactory` and whose body
        // names an escape token (issue #993, R-f, narrowed by ruling
        // 2), or under which a `Code` element carries a `Source`
        // attribute (review 1059, minor — the body then lives in the
        // external file the attribute names, where the token scan sees
        // nothing): an inline code task — its body is code the gate
        // reads as text at most — collected wherever the element sits,
        // for the walks to refuse on sight. The element's whole text
        // is here at its close, the nested children's buffers rolled
        // in, the `<Code>` included; a body naming none of the tokens
        // and carrying no external `Source` is not collected, the
        // stated boundary of a static reader.
        private void CollectCodeTask(Element element)
        {
            if (element.TaskFactory is not { } factory
                || !(NamesEscape(element.Text.ToString()) || element.CarriesExternalCode))
            {
                return;
            }

            CodeTasks.Add(new MsBuildCodeTask(element.TaskName, factory, path, element.Line, _order));
        }

        // The flag-riser of the external code body (review 1059,
        // minor): a `Code` element that carries a `Source` attribute
        // marks every `UsingTask` above it, so the code-task
        // collection refuses the element whatever its body's text
        // spells. The element name is matched ignoring case, the
        // fail-closed side: a body the gate cannot place is refused,
        // not scanned.
        private static void MarkExternalCode(Element element)
        {
            if (!element.IsExternalCode)
            {
                return;
            }

            for (Element? above = element.Parent; above is not null; above = above.Parent)
            {
                if (above.Name is "UsingTask")
                {
                    above.MarkExternal();
                }
            }
        }

        // Whether an inline task's body names what the R-f list
        // refuses: matched ignoring case, anywhere in the raw text.
        private static bool NamesEscape(string body)
        {
            foreach (string token in _codeTaskTokens)
            {
                if (body.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        // One task `Output` inside a `Target` (ruling 3, condition 2):
        // the `PropertyName` attribute names a property the task writes
        // at execution time — the same in-target set a `PropertyGroup`
        // under the `Target` defines into, and the same pass the
        // crossing task itself runs in — so the name joins the
        // `TargetProperties` lookup the contract refuses a `$(Name)`
        // defined there on, whatever the task around the `Output` and
        // whatever its order. The value carried beside the name is the
        // `TaskParameter` the output feeds, as written, the one the
        // lookup's other entries carry their raw text the same way.
        private void CollectTaskOutput(Element element)
        {
            if (element.PropertyName is not { } name || !element.UnderTarget())
            {
                return;
            }

            TargetProperties.Add(new MsBuildProperty(
                name,
                element.TaskParameter ?? string.Empty,
                path,
                element.Line,
                element.Conditioned || element.InConditionedGroup(),
                _order));
        }

        // One property definition: a definition the resolver may resolve
        // a reference to — and refuse by name — only where MSBuild
        // evaluates one, a `PropertyGroup` of the `Project` itself.
        // Everywhere else the strays answer: a watched name
        // (`IsWatchedProperty`) from every place, a `Target`'s group
        // included, for it sets the name at execution time, where it
        // feeds reference resolution, and metadata or a
        // `ProjectExtensions` writes a name the gate refuses on sight —
        // and any name at all from under a `Target` (review r40, M2),
        // for MSBuild evaluates an in-target group before the task
        // beside it runs, so the contract refuses a `$(Name)` so
        // defined instead of judging it inert. The two tails are
        // guard methods of the house shape — the guard returns, the
        // add ends the method (RCS1208) — for one name may sit in both
        // stray kinds at once.
        private void CollectProperty(Element element)
        {
            if (element.InProjectPropertyGroup())
            {
                Properties.Add(Property(element));
                return;
            }

            CollectWatchedStray(element);
            CollectUnderTarget(element);
        }

        private void CollectWatchedStray(Element element)
        {
            if (!IsWatchedProperty(element.Name))
            {
                return;
            }

            StrayProperties.Add(Property(element));
        }

        private void CollectUnderTarget(Element element)
        {
            // Only a `PropertyGroup` child defines a property — an
            // element directly under a `Target` is a task call, not a
            // definition, and MSBuild errors on it rather than setting
            // anything.
            if (element.Parent is not { Name: "PropertyGroup" } || !element.UnderTarget())
            {
                return;
            }

            TargetProperties.Add(Property(element));
        }

        private MsBuildProperty Property(Element element)
            => new(element.Name, element.Text.ToString(), path, element.Line, element.Conditioned || element.InConditionedGroup(), _order);

        private static bool IsFrameworkName(string name)
        {
            return string.Equals(name, "TargetFramework", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "TargetFrameworks", StringComparison.OrdinalIgnoreCase);
        }

        // A framework element is a declaration only where MSBuild
        // evaluates one; anywhere else it is a stray, and the resolver
        // refuses it so the project fails closed. The stray carries
        // whether it sits inside a `Target` or `UsingTask` subtree
        // (issue #971): the evaluated-files walk does not count such a
        // stray a mention — everything there runs at execution time,
        // after the evaluation that decides the frameworks — while the
        // two-file read still refuses every stray (review 1.4, item 1).
        private void CollectFramework(Element element)
        {
            MsBuildTargetFramework collected = new(
                element.Name,
                element.Text.ToString(),
                path,
                element.Line,
                element.Conditioned || element.InConditionedGroup(),
                _order,
                element.UnderTargetOrUsingTask());
            if (element.InProjectPropertyGroup())
            {
                TargetFrameworks.Add(collected);
            }
            else
            {
                StrayTargetFrameworks.Add(collected);
            }
        }

        // Whether a metadata name is one of the seven the .NET 10
        // `MSBuild` task binds from the items of its `Projects` list
        // (R-d): matched ignoring case, like MSBuild matches metadata.
        private static bool IsListMetadata(string name)
        {
            foreach (string metadata in _listMetadataNames)
            {
                if (string.Equals(metadata, name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        // Whether any name one metadata list carries sits outside the
        // cross-project allowlist (R-d): a pair list is read the way
        // the build reads `Properties` — the name before the first
        // `=`, or the whole segment when there is none, a shape the
        // build errors on and the gate fails closed into the name it
        // carries — a name list the same way without the pair. The
        // empty segments name nothing and are skipped; every other
        // name must be `Configuration` or `Platform`, and anything
        // else — another property, a framework spelling, a token the
        // gate cannot read — answers true.
        private static bool NamesOutsideAllowlist(string value)
        {
            foreach (string segment in value.Split(';'))
            {
                int equals = segment.IndexOf('=', StringComparison.Ordinal);
                string name = (equals >= 0 ? segment[..equals] : segment).Trim();
                if (name.Length is 0)
                {
                    continue;
                }

                if (!string.Equals(name, "Configuration", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(name, "Platform", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        // The moniker the write's equal-moniker arm reads: the value
        // of the LAST `TargetFramework`/`TargetFrameworks` pair of the
        // one setting list the task binds — `Properties` — trimmed,
        // and null when the gate cannot read one literally: a
        // parameter claimed under two spellings or a setting list that
        // carries an expansion token (review r40, M1 and M4), for
        // MSBuild expands the tokens before the task parses the list.
        private static string? WrittenMoniker(TaskWrite write)
        {
            if (write.DuplicateParameters
                || CarriesExpansion(write.Properties)
                || CarriesExpansion(write.RemoveProperties))
            {
                return null;
            }

            return LastFrameworkValue(write.Properties);
        }

        // Whether a task list carries an expansion token — `$(`, `@(`
        // or `%(` — MSBuild expands it before the task parses the
        // list, so the write executes whatever the literal text names.
        private static bool CarriesExpansion(string? list)
        {
            return list is not null
                && (list.Contains("$(", StringComparison.Ordinal)
                    || list.Contains("@(", StringComparison.Ordinal)
                    || list.Contains("%(", StringComparison.Ordinal));
        }

        // The value of the last framework pair of one list: the build
        // reads the list into a dictionary, so the last pair wins.
        private static string? LastFrameworkValue(string? list)
        {
            if (list is null)
            {
                return null;
            }

            string? moniker = null;
            foreach (string segment in list.Split(';'))
            {
                int equals = segment.IndexOf('=', StringComparison.Ordinal);
                if (equals >= 0 && IsFrameworkName(segment[..equals].Trim()))
                {
                    moniker = segment[(equals + 1)..].Trim();
                }
            }

            return moniker;
        }

        // The reader of `XmlReader.Create` carries line info over a
        // `StringReader`; the 0 stands for a reader that does not.
        private static int LineOf(XmlReader reader)
            => reader is IXmlLineInfo info && info.HasLineInfo() ? info.LineNumber : 0;
    }

    // One open element: its name, its line, the one scan of its
    // attributes — the raw `Condition` and `Project` values as written
    // (null when absent), whether it carries an `Sdk` attribute and
    // the names an `Sdk` element declares, the crossing task's
    // parameters where the element sits inside a `Target` (issue
    // #993), the R-d metadata attributes where it is an item, an
    // `Exec`'s `Command`, a `UsingTask`'s `TaskFactory` and `TaskName`
    // — and its parent, all read while the reader stands at the start
    // tag and carried to the element's close. The text buffer is a
    // `StringBuilder` because a value arrives as any number of text
    // and CDATA nodes.
    private sealed class Element(string name, int line, Scan scan, Element? parent)
    {
        public string Name { get; } = name;

        public int Line { get; } = line;

        public Element? Parent { get; } = parent;

        public Scan Scan { get; } = scan;

        public StringBuilder Text { get; } = new();

        public string? Condition => Scan.Condition;

        public string? Project => Scan.Project;

        public bool HasSdk => Scan.Sdk is not null;

        public TaskWrite? Task => Scan.Task;

        public string? Command => Scan.Command;

        public string? TaskFactory => Scan.TaskFactory;

        public string? TaskName => Scan.TaskName;

        public string? PropertyName => Scan.PropertyName;

        public string? TaskParameter => Scan.TaskParameter;

        public List<(string Name, string Value)>? Metadata => Scan.Metadata;

        public string? Source => Scan.Source;

        // True when the element is a `Code` element that carries a
        // `Source` attribute (review 1059, minor): RoslynCodeTaskFactory
        // keeps the task's body in the external file the attribute
        // names, so the token scan of the `UsingTask`'s text sees
        // nothing of it. The element name is matched ignoring case, the
        // fail-closed side — a body the gate cannot place is refused,
        // not scanned.
        public bool IsExternalCode
            => Name.Equals("Code", StringComparison.OrdinalIgnoreCase) && Source is not null;

        // True when a `Code` element with a `Source` attribute closed
        // under this element (`MarkExternal`): the flag the
        // `UsingTask`'s own collection refuses on. The setter is the
        // one method below, the only writer.
        public bool CarriesExternalCode { get; private set; }

        public void MarkExternal() => CarriesExternalCode = true;

        public bool Conditioned => Condition is not null;

        // True when the element or an ancestor of it is the item the
        // R-d metadata is collected from: a direct child of an
        // `ItemGroup` or an `ItemDefinitionGroup`, wherever the group
        // sits — inside a `Target` or at the top level.
        public bool IsItem => Parent is { Name: "ItemGroup" or "ItemDefinitionGroup" };

        // The element sits where MSBuild evaluates a property: directly
        // in a `PropertyGroup` whose chain up to `Project` runs only
        // through `Choose` branches — `PropertyGroup` -> (`When`|
        // `Otherwise` -> `Choose` ->)* `Project`. The same name under a
        // `Target`, in an item's metadata, in a `ProjectExtensions`, is
        // never evaluated there, so it counts as nothing here.
        public bool InProjectPropertyGroup()
        {
            if (Parent is not { Name: "PropertyGroup" } group)
            {
                return false;
            }

            Element? above = group.Parent;
            while (above is { Name: "When" or "Otherwise" } branch)
            {
                if (branch.Parent is not { Name: "Choose" } choose)
                {
                    return false;
                }

                above = choose.Parent;
            }

            return above is { Name: "Project" };
        }

        // True when anything around the element selects between values: a
        // `PropertyGroup` that carries a `Condition`, or a `Choose` — a
        // `When` or an `Otherwise` at any depth, for everything under a
        // `Choose` is one of its branches — so the element is as
        // conditioned as if it carried the `Condition` itself.
        public bool InConditionedGroup()
        {
            for (Element? above = Parent; above is not null; above = above.Parent)
            {
                if (above.Name is "Choose" or "When" or "Otherwise")
                {
                    return true;
                }

                if (above.Name is "PropertyGroup" && above.Conditioned)
                {
                    return true;
                }
            }

            return false;
        }

        // The invalid import place (review #1090, M1): the nearest
        // enclosing element of the `Choose` family — a `When`, an
        // `Otherwise`, or the `Choose` itself — or null when the
        // ancestry carries none. `When` and `Otherwise` take only
        // `Choose`, `ItemGroup` and `PropertyGroup` as children, and
        // an `Import` directly under a `Choose` is the same refusal,
        // so an `Import` with one of these anywhere above it is an
        // evaluation error (MSB4067): the place is refused by name,
        // never folded into a condition. The nearest one names the
        // place the import stands in.
        public string? InvalidImportPlace()
        {
            for (Element? above = Parent; above is not null; above = above.Parent)
            {
                if (above.Name is "Choose" or "When" or "Otherwise")
                {
                    return above.Name;
                }
            }

            return null;
        }

        // The `Condition` text an `Import` carries folded from its
        // place (#1066 and #1067): every enclosing `ImportGroup`'s
        // `Condition` and the element's own — the only conditions
        // MSBuild reads with an import, collected innermost first, the
        // element's own last (the loop walks the parents upward; the
        // order is observable only in the folded string, for a single
        // part is the only shape ever matched). A `Choose` ancestry is
        // no fold — `InvalidImportPlace` refuses it before this runs —
        // so a branch's text never poses as an import's condition
        // here. The nesting itself is valid MSBuild: `ImportGroup`
        // takes only `Import` children and no `ImportGroup` nests in
        // another, so at most ONE group part folds and the conjunction
        // is at most the group's and the element's own. One part stands
        // alone — a lone text that is exactly
        // `Exists('<the Project value>')` stays provable, for it is
        // then provably true for the named file — and two or more join
        // parenthesized each with `and`, a conjunction no admission
        // ever parses as anything but text: the exact-shape `Exists`
        // match fails on it, and the import survives, and the resolvers
        // refuse it WHERE THEY REFUSE ANY IMPORT THEY DID NOT OPEN —
        // positionally (an import after the declaration or between a
        // definition and its reference); one standing before a plain
        // declaration, where no positional refusal reads it, is simply
        // never opened (the r34 M1 stance, the same channel an
        // own-conditioned import takes on master). No
        // `Condition ?? group` coalescing — a group and an
        // own text together fold to the conjunction, an `Exists` of the
        // same path per side included (the deliberate narrowing of
        // review r34, M1: the gate refuses to guess the pair true).
        // Both facts of the fold are returned — the joined text and
        // the parts it joined (`MsBuildImport.ConditionParts` carries
        // the parts beside the text): a recognizer judges each part
        // alone, for a part a wrapper's parenthesis completes — one
        // ending in an unclosed `$(Name` — must not read clean in the
        // joined text (review #1090, N1).
        public (string? Joined, IReadOnlyList<string> Parts) FoldedImportCondition()
        {
            List<string> parts = [];
            for (Element? above = Parent; above is not null; above = above.Parent)
            {
                if (above.Name is "ImportGroup" && above.Condition is { } condition)
                {
                    parts.Add(condition);
                }
            }

            if (Condition is { } own)
            {
                parts.Add(own);
            }

            if (parts.Count is 0)
            {
                return (null, parts);
            }

            if (parts.Count is 1)
            {
                return (parts[0], parts);
            }

            StringBuilder folded = new();
            foreach (string part in parts)
            {
                if (folded.Length is not 0)
                {
                    folded.Append(" and ");
                }

                folded.Append('(').Append(part).Append(')');
            }

            return (folded.ToString(), parts);
        }

        // True when the element itself or an ancestor of it is a
        // `Target`: asked of a new element's parent, so a direct child
        // of a `Target` answers true as much as a deeper descendant —
        // the one question the attribute scan of the child hangs on.
        public bool CarriesTarget => Name is "Target" || UnderTarget();

        // True when the element sits inside a `Target` or a `UsingTask`
        // subtree (issue #971): everything under one runs at execution
        // time, after the evaluation that decides the target frameworks,
        // so framework text there — an element, a nested group, a task
        // parameter, inline task code — decides nothing. The stack this
        // reads is the same ancestry `InProjectPropertyGroup` walks.
        public bool UnderTargetOrUsingTask()
        {
            for (Element? above = Parent; above is not null; above = above.Parent)
            {
                if (above.Name is "Target" or "UsingTask")
                {
                    return true;
                }
            }

            return false;
        }

        // True when the element is a parameter declaration of an inline
        // task (issue #971): a direct child of a `ParameterGroup` that
        // is a direct child of a `UsingTask` — the exact chain MSBuild
        // reads as a task parameter, and the only one skipped as such,
        // for a `ParameterGroup` anywhere else is not a task parameter
        // declaration and an element under one fails closed into the
        // stray sweep. A parameter names what the task's code receives;
        // it writes no MSBuild property, evaluated or not, whatever its
        // name — a parameter named `TargetFramework` is as inert as one
        // named `BaseIntermediateOutputPath`. The parent links this
        // reads are the same ancestry `UnderTargetOrUsingTask` walks.
        public bool IsInlineTaskParameter()
            => Parent is { Name: "ParameterGroup", Parent.Name: "UsingTask" };

        // True when an ancestor of the element (parents upward, never
        // the element itself) is a `Target`: a task call there runs at
        // execution time — the one class of it the #993 contract
        // collects is any element carrying a `Projects` attribute. The
        // ancestry walk is deliberately narrower than
        // `UnderTargetOrUsingTask`'s: an element under a `UsingTask` is
        // an inline task's declaration or its code, never a task call,
        // and stays inert whatever its attributes name.
        public bool UnderTarget()
        {
            for (Element? above = Parent; above is not null; above = above.Parent)
            {
                if (above.Name is "Target")
                {
                    return true;
                }
            }

            return false;
        }
    }

    // The one scan of one element's start tag (`ScanAttributesOf`),
    // carried from the element's start to its close: the structural
    // attributes the reader always read, the crossing task's
    // parameters and shape flags where the element sits inside a
    // `Target` (null when it does not or carries none), the R-d
    // metadata attributes of an item (null when it carries none), an
    // `Exec`'s `Command`, a `UsingTask`'s `TaskFactory` and `TaskName`,
    // and a task `Output`'s `PropertyName` and `TaskParameter`
    // (ruling 3), each null when the element carries no such
    // attribute.
    private readonly record struct Scan(
        string? Condition,
        string? Project,
        string? Sdk,
        string? SdkName,
        string? Source,
        TaskWrite? Task,
        string? Command,
        string? TaskFactory,
        string? TaskName,
        string? PropertyName,
        string? TaskParameter,
        List<(string Name, string Value)>? Metadata);

    // The parameters of one crossing task call the #993 contract
    // judges (ruling 2026-10-30), each null when the element carries
    // no such attribute: the raw `Projects` value as written, the raw
    // text of the four property lists — `Properties` and
    // `AdditionalProperties`, read as `;`-separated `name=value`
    // pairs, `RemoveProperties` and `GlobalPropertiesToRemove`, read
    // as `;`-separated names — beside the two shape flags the contract
    // refuses on: whether the element carries a
    // `TargetAndPropertyListSeparators` attribute (R-b) and whether it
    // claims one parameter under two spellings (review r40, M4).
    private readonly record struct TaskWrite(
        string? Projects,
        string? Properties,
        string? AdditionalProperties,
        string? RemoveProperties,
        string? GlobalPropertiesToRemove,
        bool Separators,
        bool DuplicateParameters);
}
