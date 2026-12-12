namespace Sy11a.Gate.BuildLogger;

// Which exceptions the build logger's event dispatch may record instead of
// letting them escape. Moved out of Sy11aBuildLogger for its class-coupling
// budget (#288); pure predicate, no state.
internal static class RecordableExceptions
{
    // The policy forbids an unfiltered catch-all (CA1031). Event dispatch can only hit
    // these observable failure modes (event payload shapes, reflection, the state
    // dictionaries); anything else escapes so MSBuild surfaces it as a logger failure
    // instead of the build continuing without evidence.
    internal static bool IsRecordable(Exception exception)
    {
        return exception is NullReferenceException
            or InvalidCastException
            or InvalidOperationException
            or ArgumentException
            or KeyNotFoundException
            or IndexOutOfRangeException
            or NotSupportedException
            or System.Reflection.TargetException;
    }
}
