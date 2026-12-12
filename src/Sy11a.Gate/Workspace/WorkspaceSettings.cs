using System.Text.Json;
using Sy11a.Gate.Affected;

namespace Sy11a.Gate.Workspace;

// gate.json (R-002): the profile workspace's settings, parsed by hand over a
// JsonDocument so every failure names the file and the problem - an unknown
// member anywhere, a missing required member (repository, targetBranch,
// build.tool, build.solution, engine.version, and id/version inside a
// profile that is present), a value of the wrong kind, a file that is
// missing or unreadable, a file whose first bytes are the BOM of another
// encoding (#844), or one of the semantic checks below (the repository
// must be a git work-tree root, the solution must exist in it, the build
// tool must be dotnet or msbuild, the property names must be MSBuild
// identifiers, the engine version must match the running tool, and the
// profile id and version - S3c2 - must match the NuGet id and strict
// MAJOR.MINOR.PATCH[-prerelease] grammars so a crafted id cannot inject
// XML into the restore project or traverse out of the packages root).
// Every error is a WorkspaceException, which the tool turns into exit 2.
public sealed class WorkspaceSettings
{
    private WorkspaceSettings(string repository, string targetBranch, string solutionFullPath, BuildTool buildTool, IReadOnlyDictionary<string, string>? buildProperties, WorkspaceProfile? profile)
    {
        Repository = repository;
        TargetBranch = targetBranch;
        SolutionFullPath = solutionFullPath;
        BuildTool = buildTool;
        BuildProperties = buildProperties;
        Profile = profile;
    }

    public string Repository { get; }

    public string TargetBranch { get; }

    public string SolutionFullPath { get; }

    // The build tool gate.json names (R-002 build.tool): `dotnet` is the
    // .NET SDK dotnet build (the tool's default), `msbuild` is Visual
    // Studio's msbuild.exe. Exposed as a typed value so callers (BuildRunner
    // and MsBuildResolver) do not re-string-match.
    public BuildTool BuildTool { get; }

    public IReadOnlyDictionary<string, string>? BuildProperties { get; }

    public WorkspaceProfile? Profile { get; }

    public static async Task<WorkspaceSettings> LoadAsync(string workspacePath, string runningEngineVersion, string toolName, CancellationToken ct)
    {
        string settingsPath = Path.Combine(workspacePath, "gate.json");
        using JsonDocument document = ReadDocument(settingsPath);
        JsonElement root = RequireObject(document.RootElement, "gate.json", settingsPath);

        DisallowUnknownMembers(root, ["repository", "targetBranch", "build", "profile", "engine"], settingsPath);
        string repository = await ValidateRepositoryAsync(RequiredString(root, "repository", settingsPath), settingsPath, ct).ConfigureAwait(false);
        string targetBranch = ValidateTargetBranch(RequiredString(root, "targetBranch", settingsPath), settingsPath);

        JsonElement build = RequireObject(RequiredMember(root, "build", settingsPath), "build", settingsPath);
        DisallowUnknownMembers(build, ["tool", "solution", "properties"], settingsPath);
        BuildTool buildTool = ParseBuildTool(RequiredString(build, "tool", settingsPath), settingsPath);
        string solutionFullPath = ValidateSolution(RequiredString(build, "solution", settingsPath), repository, settingsPath);
        IReadOnlyDictionary<string, string>? buildProperties = ReadBuildProperties(build, settingsPath);
        WorkspaceProfile? profile = ReadProfile(root, settingsPath);

        JsonElement engine = RequireObject(RequiredMember(root, "engine", settingsPath), "engine", settingsPath);
        DisallowUnknownMembers(engine, ["version"], settingsPath);
        ValidateEngineVersion(RequiredString(engine, "version", settingsPath), runningEngineVersion, toolName, settingsPath);
        return new WorkspaceSettings(repository, targetBranch, solutionFullPath, buildTool, buildProperties, profile);
    }

    private static JsonDocument ReadDocument(string settingsPath)
    {
        if (!File.Exists(settingsPath))
        {
            throw new WorkspaceException($"{settingsPath}: gate.json not found; the workspace needs one (R-002)");
        }

        try
        {
            return JsonDocument.Parse(ReadText(settingsPath));
        }
        catch (JsonException ex)
        {
            throw new WorkspaceException($"{settingsPath}: invalid gate.json: {FirstLineOf(ex.Message)}", ex);
        }
        catch (IOException ex)
        {
            throw new WorkspaceException($"{settingsPath}: cannot read gate.json: {ex.Message}", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new WorkspaceException($"{settingsPath}: cannot read gate.json: {ex.Message}", ex);
        }
    }

    // The text of gate.json (#844): the file is UTF-8, like the AI items
    // the harnesses read and like the repository's own settings file. The
    // bytes are read and handed to the decode the Gate layer keeps for
    // every settings text, so the BOM table and its refusal words are the
    // ones the settings file's own reader answers too; the refusal is
    // worded here into the WorkspaceException this reader reports every
    // gate.json problem with - File.ReadAllText would have read the file
    // in the encoding its BOM names.
    private static string ReadText(string settingsPath)
    {
        if (!SettingsText.TryDecode(File.ReadAllBytes(settingsPath), out string? text, out string? refusal))
        {
            throw new WorkspaceException($"{settingsPath}: gate.json {refusal}");
        }

        return text!;
    }

    private static async Task<string> ValidateRepositoryAsync(string repository, string settingsPath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(repository))
        {
            throw new WorkspaceException($"{settingsPath}: repository must not be empty");
        }

        string normalised = repository.Replace('\\', '/');
        if (!Path.IsPathFullyQualified(normalised))
        {
            throw new WorkspaceException($"{settingsPath}: repository '{repository}' must be an absolute path");
        }

        if (!Directory.Exists(normalised))
        {
            throw new WorkspaceException($"{settingsPath}: repository '{repository}' is not an existing directory");
        }

        string fullRepository = Path.GetFullPath(normalised);
        string topLevel = await RunTopLevelAsync(fullRepository, settingsPath, ct).ConfigureAwait(false);
        if (!PathHelper.PathsEqual(fullRepository, topLevel))
        {
            throw new WorkspaceException($"{settingsPath}: repository '{repository}' is not the git work-tree root ({topLevel} is)");
        }

        return fullRepository;
    }

    private static async Task<string> RunTopLevelAsync(string repository, string settingsPath, CancellationToken ct)
    {
        try
        {
            string output = await GitChanges.RunGitAsync(repository, ["rev-parse", "--show-toplevel"], hint: string.Empty, tempIndex: null, ct).ConfigureAwait(false);
            return output.Trim();
        }
        catch (AffectedException ex)
        {
            throw new WorkspaceException($"{settingsPath}: repository '{repository}' is not a git work-tree root: {FirstLineOf(ex.Message)}", ex);
        }
    }

    private static string ValidateTargetBranch(string targetBranch, string settingsPath)
    {
        if (string.IsNullOrWhiteSpace(targetBranch))
        {
            throw new WorkspaceException($"{settingsPath}: targetBranch must not be empty");
        }

        return targetBranch;
    }

    // Parse the build tool gate.json names. Two values are accepted today
    // (R-002): 'dotnet' (the .NET SDK dotnet build, the tool's default) and
    // 'msbuild' (Visual Studio's msbuild.exe, 0006 step 2 round msbuild).
    // The msbuild run still goes through the same dotnet-recognised command
    // line shape (target, -noAutoResponse, -nodeReuse:false, the inject
    // targets and properties); the differences live in BuildRunner (no
    // 'build' verb, the logger slot replaced by a binlog) and in
    // MsBuildResolver (the vswhere / PATH lookup of msbuild.exe itself).
    // Any other value is refused with the same wording the previous code
    // used so the operator's gate.json files keep working.
    private static BuildTool ParseBuildTool(string tool, string settingsPath)
    {
        if (string.Equals(tool, "dotnet", StringComparison.Ordinal))
        {
            return BuildTool.Dotnet;
        }

        if (string.Equals(tool, "msbuild", StringComparison.Ordinal))
        {
            return BuildTool.MsBuild;
        }

        throw new WorkspaceException($"{settingsPath}: build.tool '{tool}' is not supported; only 'dotnet' and 'msbuild' are");
    }

    private static string ValidateSolution(string solution, string repository, string settingsPath)
    {
        if (string.IsNullOrWhiteSpace(solution))
        {
            throw new WorkspaceException($"{settingsPath}: build.solution must not be empty");
        }

        string normalised = solution.Replace('\\', '/');
        // Rooted, not absolute: the root is asked for (Path.GetPathRoot), not for a fully qualified path (#1118).
        if (!string.IsNullOrEmpty(Path.GetPathRoot(normalised)))
        {
            throw new WorkspaceException($"{settingsPath}: build.solution '{solution}' must be a path relative to the repository");
        }

        string solutionFullPath = Path.GetFullPath(Path.Combine(repository, normalised));
        if (!File.Exists(solutionFullPath))
        {
            throw new WorkspaceException($"{settingsPath}: build.solution '{solution}' does not exist in the repository");
        }

        return solutionFullPath;
    }

    private static IReadOnlyDictionary<string, string>? ReadBuildProperties(JsonElement build, string settingsPath)
    {
        if (!build.TryGetProperty("properties", out JsonElement value) || value.ValueKind is JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind is not JsonValueKind.Object)
        {
            throw new WorkspaceException($"{settingsPath}: gate.json member 'properties' must be an object");
        }

        Dictionary<string, string> properties = [with(StringComparer.Ordinal)];
        foreach (JsonProperty property in value.EnumerateObject())
        {
            if (property.Value.ValueKind is not JsonValueKind.String)
            {
                throw new WorkspaceException($"{settingsPath}: build.properties '{property.Name}' must be a string");
            }

            if (!IsMsBuildPropertyName(property.Name))
            {
                throw new WorkspaceException($"{settingsPath}: build.properties '{property.Name}' is not a valid MSBuild property name");
            }

            if (!WorkspaceDefaults.AllowedBuildProperties.Contains(property.Name))
            {
                throw new WorkspaceException($"{settingsPath}: build.properties '{property.Name}' is not on the build.properties allow-list");
            }

            properties[property.Name] = property.Value.GetString()!;
        }

        return properties;
    }

    // gate.json's `profile`: required-shape id/version (S3c2). The id has
    // to follow the NuGet grammar and the version has to be a strict
    // MAJOR.MINOR.PATCH[-prerelease], because the bytes flow into the
    // restore project's PackageDownload Include/Version. The check lives
    // in WorkspaceProfile.Validate so ProfilePackage can call the same
    // function on the already-loaded values (defence in depth - a path
    // that gates.json would still reach through a tampered workspace
    // object can only happen after WorkspaceSettings loaded it).
    private static WorkspaceProfile? ReadProfile(JsonElement root, string settingsPath)
    {
        if (!root.TryGetProperty("profile", out JsonElement profile) || profile.ValueKind is JsonValueKind.Null)
        {
            return null;
        }

        DisallowUnknownMembers(RequireObject(profile, "profile", settingsPath), ["id", "version"], settingsPath);
        string id = RequiredString(profile, "id", settingsPath);
        string version = RequiredString(profile, "version", settingsPath);
        string? error = WorkspaceProfile.Validate(id, version);
        if (error is not null)
        {
            throw new WorkspaceException(error);
        }

        return new WorkspaceProfile(id, version);
    }

    private static void ValidateEngineVersion(string engineVersion, string runningEngineVersion, string toolName, string settingsPath)
    {
        if (string.Equals(engineVersion, runningEngineVersion, StringComparison.Ordinal))
        {
            return;
        }

        throw new WorkspaceException($"{settingsPath}: engine.version '{engineVersion}' does not match the running {toolName} '{runningEngineVersion}'");
    }

    private static JsonElement RequireObject(JsonElement element, string name, string settingsPath)
    {
        if (element.ValueKind is not JsonValueKind.Object)
        {
            throw new WorkspaceException($"{settingsPath}: gate.json member '{name}' must be an object");
        }

        return element;
    }

    private static JsonElement RequiredMember(JsonElement parent, string name, string settingsPath)
    {
        if (!parent.TryGetProperty(name, out JsonElement value))
        {
            throw new WorkspaceException($"{settingsPath}: gate.json member '{name}' is required");
        }

        return value;
    }

    private static string RequiredString(JsonElement parent, string name, string settingsPath)
    {
        JsonElement value = RequiredMember(parent, name, settingsPath);
        if (value.ValueKind is not JsonValueKind.String)
        {
            throw new WorkspaceException($"{settingsPath}: gate.json member '{name}' must be a string");
        }

        return value.GetString()!;
    }

    private static void DisallowUnknownMembers(JsonElement element, string[] known, string settingsPath)
    {
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (Array.IndexOf(known, property.Name) < 0)
            {
                throw new WorkspaceException($"{settingsPath}: gate.json member '{property.Name}' is unknown");
            }
        }
    }

    // An MSBuild identifier: a letter or '_', then letters, digits, '_' or
    // '-'. Validated here so a crafted name cannot smuggle another switch
    // onto the build's command line in BuildRunner.
    private static bool IsMsBuildPropertyName(string name)
    {
        if (name.Length is 0 || !IsLetterOrUnderscore(name[0]))
        {
            return false;
        }

        foreach (char c in name[1..])
        {
            if (!IsLetterOrUnderscore(c) && !char.IsAsciiDigit(c) && c is not '-')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsLetterOrUnderscore(char c) => c is '_' || char.IsAsciiLetter(c);

    private static string FirstLineOf(string message)
    {
        int newline = message.IndexOfAny(['\r', '\n']);
        return (newline < 0 ? message : message[..newline]).TrimEnd();
    }
}