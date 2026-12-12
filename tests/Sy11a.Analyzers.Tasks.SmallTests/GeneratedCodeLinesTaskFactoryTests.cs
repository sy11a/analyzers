using Microsoft.Build.Framework;

namespace Sy11a.Analyzers.Tasks.SmallTests;

/// <summary>
/// The factory the package's UsingTask names (#1368 C1): it declares the inline task's ParameterGroup once (five inputs, all
/// required) and makes tasks that take their values through <see cref="IGeneratedTask"/>.
/// </summary>
public sealed class GeneratedCodeLinesTaskFactoryTests
{
    private static readonly (string Name, Type Type)[] _expected =
    [
        ("CompileItems", typeof(ITaskItem[])),
        ("ProjectDirectory", typeof(string)),
        ("BaseIntermediateOutputPath", typeof(string)),
        ("BaseOutputPath", typeof(string)),
        ("File", typeof(string)),
    ];

    [Fact]
    public void GetTaskParameters_AreTheFiveRequiredInputs()
    {
        TaskPropertyInfo[] parameters = new GeneratedCodeLinesTaskFactory().GetTaskParameters();

        Assert.Equal(_expected.Select(p => p.Name), parameters.Select(p => p.Name), StringComparer.Ordinal);
        Assert.Equal(_expected.Select(p => p.Type), parameters.Select(p => p.PropertyType));
        Assert.NotEmpty(parameters);
        Assert.All(parameters, p =>
        {
            Assert.True(p.Required, p.Name);
            Assert.False(p.Output, p.Name);
        });
    }

    // The in-tree inline copy declares the same ParameterGroup, so MSBuild checks and passes the inputs the same way in-tree
    // and in a consumer.
    [Fact]
    public void GetTaskParameters_MatchTheInlineTasksParameterGroup()
    {
        TaskPropertyInfo[] parameters = new GeneratedCodeLinesTaskFactory().GetTaskParameters();

        Assert.Equal(
            InlineGeneratedCodeTask.Parameters(),
            [.. parameters.Select(p => (p.Name, p.PropertyType.FullName!, p.Required))]);
    }

    [Fact]
    public void SetPropertyValue_RoundTripsThroughGetPropertyValue()
    {
        GeneratedCodeLinesTaskFactory factory = new();
        IGeneratedTask task = (IGeneratedTask)factory.CreateTask(taskFactoryLoggingHost: null!);
        ITaskItem[] items = [new FakeTaskItem("Program.cs")];

        foreach (TaskPropertyInfo parameter in factory.GetTaskParameters())
        {
            Assert.Null(task.GetPropertyValue(parameter));
            object value = parameter.PropertyType == typeof(string) ? "value of " + parameter.Name : items;
            task.SetPropertyValue(parameter, value);
            Assert.Same(value, task.GetPropertyValue(parameter));
        }
    }

    [Fact]
    public void SetPropertyValue_OfAnUnknownParameter_Throws()
    {
        IGeneratedTask task = (IGeneratedTask)new GeneratedCodeLinesTaskFactory().CreateTask(taskFactoryLoggingHost: null!);
        TaskPropertyInfo unknown = new("Unknown", typeof(string), output: false, required: false);

        ArgumentException set = Assert.Throws<ArgumentException>(() => task.SetPropertyValue(unknown, "x"));
        ArgumentException get = Assert.Throws<ArgumentException>(() => task.GetPropertyValue(unknown));

        Assert.Equal("property", set.ParamName);
        Assert.Contains("'Unknown'", get.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SetPropertyValue_OfNoParameter_ThrowsArgumentNull()
    {
        IGeneratedTask task = (IGeneratedTask)new GeneratedCodeLinesTaskFactory().CreateTask(taskFactoryLoggingHost: null!);

        _ = Assert.Throws<ArgumentNullException>(() => task.SetPropertyValue(null!, "x"));
    }

    [Fact]
    public void Factory_NamesItsTaskTypeAndInitializesForAnyBody()
    {
        GeneratedCodeLinesTaskFactory factory = new();

        Assert.Equal(nameof(GeneratedCodeLinesTaskFactory), factory.FactoryName);
        Assert.Equal(typeof(GeneratedCodeLinesTask), factory.TaskType);
        Assert.True(factory.Initialize(InlineGeneratedCodeTask.TaskName, new Dictionary<string, TaskPropertyInfo>(StringComparer.Ordinal), string.Empty, taskFactoryLoggingHost: null!));
        ITask task = factory.CreateTask(taskFactoryLoggingHost: null!);
        _ = Assert.IsType<GeneratedCodeLinesTask>(task);
        Assert.NotSame(task, factory.CreateTask(taskFactoryLoggingHost: null!));
        factory.CleanupTask(task);
    }
}
