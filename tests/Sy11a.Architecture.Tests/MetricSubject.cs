namespace Sy11a.Architecture.Tests;

/// <summary>
/// One symbol under test: its source, its documentation comment id (the manifest's <c>symbol</c>), its display string (the
/// <c>{0}</c> of the messages) and the identifier its diagnostics are located on.
/// </summary>
internal sealed record MetricSubject(string Source, string DocumentationId, string Display, string Identifier);
