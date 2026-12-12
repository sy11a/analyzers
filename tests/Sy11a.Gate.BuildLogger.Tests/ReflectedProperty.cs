namespace Sy11a.Gate.BuildLogger.Tests;

// The in-process property shape: an object exposing Name and EvaluatedValue, read by reflection.
internal sealed record ReflectedProperty(string Name, string? EvaluatedValue);
