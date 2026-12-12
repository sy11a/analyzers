using System.Globalization;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;

namespace Sy11a.Catalog.Cli;

internal static partial class AuditBuildFiles
{
    public static void WriteAuditGlobalconfig(string path, IReadOnlyList<string> ruleIds)
    {
        StringBuilder sb = new();
        _ = sb.AppendLine("is_global = true");
        _ = sb.AppendLine("global_level = 1000");
        foreach (string ruleId in ruleIds.Order(StringComparer.Ordinal))
        {
            _ = sb.Append("dotnet_diagnostic.").Append(ruleId).AppendLine(".severity = warning");
        }
        File.WriteAllText(path, sb.ToString());
    }

    public static void WriteAuditTargets(string path, HashSet<string> auditFileNames, IReadOnlyList<string> analyzerPaths, string auditGlobalconfigPath)
        => WriteAuditTargetsCore(path, auditFileNames, analyzerPaths, auditGlobalconfigPath, testGlobalconfigPath: null);

    public static void WriteAuditTargetsWithTestConfig(string path, HashSet<string> auditFileNames, IReadOnlyList<string> analyzerPaths, string productionGlobalconfigPath, string testGlobalconfigPath)
        => WriteAuditTargetsCore(path, auditFileNames, analyzerPaths, productionGlobalconfigPath, testGlobalconfigPath);

    private static void WriteAuditTargetsCore(
        string path,
        HashSet<string> auditFileNames,
        IReadOnlyList<string> analyzerPaths,
        string productionGlobalconfigPath,
        string? testGlobalconfigPath)
    {
        StringBuilder sb = new();
        _ = sb.AppendLine("<Project>");
        _ = sb.AppendLine();
        AppendAuditPropertyGroup(sb);
        _ = sb.AppendLine();
        AppendProductionEditorConfig(sb, productionGlobalconfigPath);
        _ = sb.AppendLine();
        AppendAddAnalyzersTarget(sb, auditFileNames, analyzerPaths);
        _ = sb.AppendLine();
        if (!string.IsNullOrEmpty(testGlobalconfigPath))
        {
            AppendAddTestProjectsConfigTarget(sb, testGlobalconfigPath);
            _ = sb.AppendLine();
        }
        AppendRecordCompiledProjectTarget(sb);
        _ = sb.AppendLine("</Project>");
        _ = sb.AppendLine();
        File.WriteAllText(path, sb.ToString());
    }

    private static void AppendAuditPropertyGroup(StringBuilder sb)
    {
        _ = sb.AppendLine(
            "  <PropertyGroup Condition=\"'$(Sy11aAuditRunDir)' != '' And '$(Language)' == 'C#'\">");
        _ = sb.AppendLine(
            "    <ErrorLog>$([System.IO.Path]::Combine($(MSBuildProjectDirectory), $(IntermediateOutputPath)))sy11a-audit.sarif,version=2.1</ErrorLog>");
        _ = sb.AppendLine("  </PropertyGroup>");
    }

    private static void AppendProductionEditorConfig(StringBuilder sb, string productionGlobalconfigPath)
    {
        _ = sb.AppendLine(
            "  <!-- GlobalAnalyzerConfigFiles would never reach the compiler from a .targets file: Microsoft.Managed.Core.targets turns it into EditorConfigFiles once at evaluation time, before any .targets is imported. Use EditorConfigFiles here. The test copy is added in Sy11aAuditAddTestProjectsGlobalConfig because VSTest sets IsTestProject but xunit.v3 / Microsoft.Testing.Platform only set IsTestingPlatformApplication, which their .targets set after ours is imported. -->");
        _ = sb.AppendLine(
            "  <ItemGroup Condition=\"'$(Sy11aAuditRunDir)' != '' And '$(Language)' == 'C#'\">");
        AppendEditorConfigFilesInclude(sb, indent: "    ", productionGlobalconfigPath);
        _ = sb.AppendLine("  </ItemGroup>");
    }

    // The one `<EditorConfigFiles Include="..." />` line both item groups
    // write: the path escaped and quoted, the element closed.
    private static void AppendEditorConfigFilesInclude(StringBuilder sb, string indent, string globalconfigPath)
    {
        _ = sb.Append(indent).Append("<EditorConfigFiles Include=\"")
            .Append(XmlEscape(globalconfigPath))
            .AppendLine("\" />");
    }

    private static void AppendAddAnalyzersTarget(StringBuilder sb, HashSet<string> auditFileNames, IReadOnlyList<string> analyzerPaths)
    {
        _ = sb.AppendLine("  <Target Name=\"Sy11aAuditAddAnalyzers\"");
        _ = sb.AppendLine("          BeforeTargets=\"CoreCompile\"");
        _ = sb.AppendLine("          Condition=\"'$(Sy11aAuditRunDir)' != '' And '$(Language)' == 'C#'\">");
        _ = sb.AppendLine("    <ItemGroup>");
        foreach (string fileName in auditFileNames.Order(StringComparer.OrdinalIgnoreCase))
        {
            _ = sb.Append("      <Analyzer Remove=\"@(Analyzer)\" Condition=\"'%(Filename)%(Extension)' == '")
                .Append(XmlEscape(fileName))
                .AppendLine("'\" />");
        }
        foreach (string analyzerPath in analyzerPaths.Order(StringComparer.Ordinal))
        {
            _ = sb.Append("      <Analyzer Include=\"").Append(XmlEscape(analyzerPath)).AppendLine("\" />");
        }
        _ = sb.AppendLine("    </ItemGroup>");
        _ = sb.AppendLine("  </Target>");
    }

    private static void AppendAddTestProjectsConfigTarget(StringBuilder sb, string testGlobalconfigPath)
    {
        _ = sb.AppendLine("  <Target Name=\"Sy11aAuditAddTestProjectsGlobalConfig\"");
        _ = sb.AppendLine("          BeforeTargets=\"BeforeCompile;CoreCompile\"");
        _ = sb.AppendLine("          Condition=\"'$(Sy11aAuditRunDir)' != '' And '$(Language)' == 'C#' And ('$(IsTestProject)' == 'true' Or '$(IsTestingPlatformApplication)' == 'true')\">");
        _ = sb.AppendLine("    <ItemGroup>");
        AppendEditorConfigFilesInclude(sb, indent: "      ", testGlobalconfigPath);
        _ = sb.AppendLine("    </ItemGroup>");
        _ = sb.AppendLine("  </Target>");
    }

    private static void AppendRecordCompiledProjectTarget(StringBuilder sb)
    {
        _ = sb.AppendLine("  <Target Name=\"Sy11aAuditRecordCompiledProject\"");
        _ = sb.AppendLine("          BeforeTargets=\"CoreCompile\"");
        _ = sb.AppendLine("          Condition=\"'$(Sy11aAuditRunDir)' != '' And '$(Language)' == 'C#'\">");
        _ = sb.AppendLine("    <Delete");
        _ = sb.AppendLine("      Files=\"$([System.IO.Path]::Combine($(MSBuildProjectDirectory), $(IntermediateOutputPath)))sy11a-audit.sarif\"");
        _ = sb.AppendLine("      ContinueOnError=\"true\" />");
        _ = sb.AppendLine("    <WriteLinesToFile");
        _ = sb.AppendLine("      File=\"$([System.IO.Path]::Combine($(Sy11aAuditRunDir), '$([System.Guid]::NewGuid()).txt'))\"");
        _ = sb.AppendLine("      Lines=\"$(MSBuildProjectName)|$(TargetFramework)|$([System.IO.Path]::Combine($(MSBuildProjectDirectory), $(IntermediateOutputPath)))sy11a-audit.sarif|$(MSBuildProjectFullPath)\"");
        _ = sb.AppendLine("      Overwrite=\"true\" />");
        _ = sb.AppendLine("  </Target>");
    }

    public static void TransformPolicyGlobalconfig(string sourcePath, string targetPath, int globalLevel)
    {
        using StreamReader reader = new(sourcePath);
        StringBuilder sb = new();
        string? lineText;
        while ((lineText = reader.ReadLine()) is not null)
        {
            if (GlobalLevelLineRegex.IsMatch(lineText))
            {
                _ = sb.Append("global_level = ")
                    .Append(globalLevel.ToString(CultureInfo.InvariantCulture))
                    .Append('\n');
                continue;
            }
            Match match = PolicySeverityLineRegex.Match(lineText);
            if (match.Success)
            {
                string newSeverity = LowerSeverity(match.Groups["severity"].Value);
                _ = sb.Append(match.Groups["prefix"].Value).Append(newSeverity).Append(match.Groups["suffix"].Value).Append('\n');
                continue;
            }
            _ = sb.Append(lineText).Append('\n');
        }
        File.WriteAllText(targetPath, sb.ToString());
    }

    private static string LowerSeverity(string severity)
        => string.Equals(severity, "error", StringComparison.OrdinalIgnoreCase) ? "warning" : severity;

    private static string XmlEscape(string value)
        => SecurityElement.Escape(value);

    [GeneratedRegex(@"^(?<prefix>\s*(?:dotnet_diagnostic\.[A-Za-z0-9_]+(?:\.category-[A-Za-z0-9_-]+)?\.severity|dotnet_analyzer_diagnostic(?:\.category-[A-Za-z0-9_-]+)?\.severity|dotnet_naming_rule\.[A-Za-z0-9_-]+\.severity)\s*=\s*)(?<severity>\S+)(?<suffix>\s*)$", RegexOptions.NonBacktracking)]
    private static partial Regex PolicySeverityLineRegex { get; }

    [GeneratedRegex(@"^\s*global_level\s*=\s*\d+\s*$", RegexOptions.NonBacktracking)]
    private static partial Regex GlobalLevelLineRegex { get; }
}