using System.Collections.Frozen;
using System.Text;

namespace Sy11a.Gate.BuildLogger;

// The compiler-task classification of the build logger (plan 0001 M7, T71): which
// task names the logger records, which tasks run the compiler under another name
// (fix 4, security review), and which command lines invoke the compiler. Moved out
// of Sy11aBuildLogger for its class-coupling budget (#288); pure functions, no state.
internal static class CompilerTaskClassifier
{
    internal const string CscTaskName = "Csc";

    // The SDK's editorconfig task family: GenerateMSBuildEditorConfigFileCore (and any
    // UsingTask override registered under a name with the same prefix).
    private const string EditorConfigTaskPrefix = "GenerateMSBuildEditorConfig";

    // The Roslyn build-tasks assembly whose file name the compiler's `Csc` (and `Vbc`)
    // tasks come from. The non-compiler tasks this assembly also ships are allowlisted
    // below; any other task name loaded from this assembly is treated as a compiler
    // task registered under another name and fails the record closed (fix 4,
    // security review).
    private const string CodeAnalysisAssemblyFileName = "Microsoft.Build.Tasks.CodeAnalysis.dll";

    // The Roslyn build-tasks namespace. The SDK invokes some tasks from this
    // assembly under their full type name and some under their short name; the
    // compiler-relevant check strips this prefix before looking up the allowlist.
    private const string CodeAnalysisTaskNamespace = "Microsoft.CodeAnalysis.BuildTasks.";

    // The SDK's non-compiler task names from Microsoft.Build.Tasks.CodeAnalysis.dll,
    // taken from the SDK 10.0.106 install (no *.tasks file ships in this SDK; the
    // source is the targets' <UsingTask> declarations):
    //   /usr/lib64/dotnet/sdk/10.0.106/Microsoft.Common.tasks
    //     CopyRefAssembly              (ref-assembly copy)
    //   /usr/lib64/dotnet/sdk/10.0.106/Roslyn/Microsoft.Managed.Core.targets
    //     MapSourceRoots               (source-root mapping)
    //     ShowMessageForImplicitlySkipAnalyzers (a message)
    //     GenerateMSBuildEditorConfig  (editor-config generator)
    // The same targets also register Csc and Vbc from this assembly; they are
    // compilers and stay out of this set.
    private static readonly FrozenSet<string> _nonCompilerCodeAnalysisTaskNames =
        new[]
        {
            "CopyRefAssembly",
            "MapSourceRoots",
            "ShowMessageForImplicitlySkipAnalyzers",
            "GenerateMSBuildEditorConfig",
        }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    internal static bool IsRecordedTask(string taskName)
    {
        return taskName.Equals(CscTaskName, StringComparison.OrdinalIgnoreCase)
            || IsEditorConfigTask(taskName);
    }

    internal static bool IsEditorConfigTask(string taskName)
        => taskName.StartsWith(EditorConfigTaskPrefix, StringComparison.OrdinalIgnoreCase);

    // A task is compiler-relevant when its name is Csc, or when it was loaded from
    // the SDK's CodeAnalysis dll and is not one of that dll's known non-compiler
    // tasks (fix 4, security review). The file-name match tolerates the SDK's
    // alternate binfx/Microsoft.Build.Tasks.CodeAnalysis.Sdk.dll layout (the
    // primary `Csc`/`Vbc` UsingTasks always use the un-Sdk'd name on .NET 10).
    // The SDK invokes some tasks under their full type name (MapSourceRoots) and
    // some under their short name (GenerateMSBuildEditorConfig); the allowlist
    // is keyed on the canonical short class name, and the `Microsoft.CodeAnalysis.
    // BuildTasks.` prefix is stripped before the lookup.
    internal static bool IsCompilerRelevantTask(string taskName, string taskAssemblyLocation)
    {
        if (string.IsNullOrEmpty(taskAssemblyLocation))
        {
            return false;
        }

        if (!string.Equals(
                Path.GetFileName(taskAssemblyLocation),
                CodeAnalysisAssemblyFileName,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string shortName = taskName;
        if (shortName.StartsWith(CodeAnalysisTaskNamespace, StringComparison.OrdinalIgnoreCase))
        {
            shortName = shortName[CodeAnalysisTaskNamespace.Length..];
        }

        return !_nonCompilerCodeAnalysisTaskNames.Contains(shortName);
    }

    // The command line invokes the compiler when the first token's file name is
    // csc / csc.exe / csc.dll, or when the first token is dotnet / dotnet.exe,
    // the second is exec, and the third's file name is csc.dll (the .NET 10
    // apphost launches the compiler as a managed dll). Anything else - including
    // a script-wrapped invocation like `cmd /c csc` or `bash -c "csc ..."` - is
    // out of reach and lands in the residual the Sy11aBuildLogger class comment
    // names.
    internal static bool IsCompilerCommandLine(string commandLine)
    {
        if (commandLine.Length is 0)
        {
            return false;
        }

        List<string> tokens = TokenizeCommandLine(commandLine);
        if (tokens.Count is 0)
        {
            return false;
        }

        if (IsCscFileName(Path.GetFileName(tokens[0])))
        {
            return true;
        }

        return tokens.Count >= 3
            && IsDotnetFileName(Path.GetFileName(tokens[0]))
            && string.Equals(tokens[1], "exec", StringComparison.OrdinalIgnoreCase)
            && IsCscFileName(Path.GetFileName(tokens[2]));
    }

    private static bool IsCscFileName(string fileName)
    {
        return string.Equals(fileName, "csc", StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, "csc.exe", StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, "csc.dll", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDotnetFileName(string fileName)
    {
        return string.Equals(fileName, "dotnet", StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, "dotnet.exe", StringComparison.OrdinalIgnoreCase);
    }

    // Splits a command line into whitespace-separated tokens, honouring "..." and
    // '...' as quoting. Backslashes do not escape; the SDK's Csc command line
    // never has a backslash before a quote in the tokens this check inspects.
    internal static List<string> TokenizeCommandLine(string commandLine)
    {
        List<string> tokens = [];
        StringBuilder current = new();
        char quoteChar = '\0';
        bool inQuotes = false;
        foreach (char c in commandLine)
        {
            if (inQuotes)
            {
                if (c == quoteChar)
                {
                    inQuotes = false;
                }
                else
                {
                    _ = current.Append(c);
                }
            }
            else if (char.IsWhiteSpace(c))
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    _ = current.Clear();
                }
            }
            else if (c is '"' or '\'')
            {
                inQuotes = true;
                quoteChar = c;
            }
            else
            {
                _ = current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }
}
