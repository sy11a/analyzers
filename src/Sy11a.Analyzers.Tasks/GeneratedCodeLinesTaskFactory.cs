using System;
using System.Collections.Generic;
using Microsoft.Build.Framework;

namespace Sy11a.Analyzers.Tasks;

// The factory the package's targets name for Sy11aComputeGeneratedCodeLines
// (`UsingTask TaskFactory=...`). MSBuild hands an item list only to an
// array-typed parameter, and a task MSBuild reflects over needs one public
// property per parameter: an ITaskItem[] property is CA1819, a write-only one
// CA1044. A factory-made task (IGeneratedTask) takes its values through
// SetPropertyValue instead, so the parameters are declared here, once, with the
// types and Required flags the inline task's ParameterGroup had, and MSBuild
// checks and passes them exactly as it did for the inline task.
public sealed class GeneratedCodeLinesTaskFactory : ITaskFactory
{
    /// <inheritdoc />
    public string FactoryName => nameof(GeneratedCodeLinesTaskFactory);

    /// <inheritdoc />
    public Type TaskType => typeof(GeneratedCodeLinesTask);

    /// <inheritdoc />
    public bool Initialize(string taskName, IDictionary<string, TaskPropertyInfo> parameterGroup, string taskBody, IBuildEngine taskFactoryLoggingHost)
        => true;

    /// <inheritdoc />
    public TaskPropertyInfo[] GetTaskParameters() => GeneratedCodeLinesTask.Parameters();

    /// <inheritdoc />
    public ITask CreateTask(IBuildEngine taskFactoryLoggingHost) => new GeneratedCodeLinesTask();

    /// <inheritdoc />
    public void CleanupTask(ITask task)
    {
        // The task holds nothing to release.
    }
}
