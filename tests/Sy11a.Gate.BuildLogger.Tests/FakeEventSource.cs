using Microsoft.Build.Framework;

namespace Sy11a.Gate.BuildLogger.Tests;

// A fake MSBuild event source: the tests raise events through AnyEventRaised, the only
// event the build logger subscribes to.
internal sealed class FakeEventSource : IEventSource4
{
    public event BuildMessageEventHandler? MessageRaised { add { } remove { } }
    public event BuildErrorEventHandler? ErrorRaised { add { } remove { } }
    public event BuildWarningEventHandler? WarningRaised { add { } remove { } }
    public event BuildStartedEventHandler? BuildStarted { add { } remove { } }
    public event BuildFinishedEventHandler? BuildFinished { add { } remove { } }
    public event ProjectStartedEventHandler? ProjectStarted { add { } remove { } }
    public event ProjectFinishedEventHandler? ProjectFinished { add { } remove { } }
    public event TargetStartedEventHandler? TargetStarted { add { } remove { } }
    public event TargetFinishedEventHandler? TargetFinished { add { } remove { } }
    public event TaskStartedEventHandler? TaskStarted { add { } remove { } }
    public event TaskFinishedEventHandler? TaskFinished { add { } remove { } }
    public event CustomBuildEventHandler? CustomEventRaised { add { } remove { } }
    public event BuildStatusEventHandler? StatusEventRaised { add { } remove { } }
    public event TelemetryEventHandler? TelemetryLogged { add { } remove { } }
    public event AnyEventHandler? AnyEventRaised;

    public bool TaskInputsRequested { get; private set; }

    public bool EvaluationPropertiesAndItemsRequested { get; private set; }

    public void IncludeEvaluationMetaprojects()
    {
    }

    public void IncludeEvaluationProfiles()
    {
    }

    public void IncludeTaskInputs() => TaskInputsRequested = true;

    public void IncludeEvaluationPropertiesAndItems() => EvaluationPropertiesAndItemsRequested = true;

    public void Raise(BuildEventArgs e) => AnyEventRaised?.Invoke(this, e);
}
