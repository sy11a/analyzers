using Microsoft.CodeAnalysis;

namespace Sy11a.Arch.Tests;

/// <summary>
/// One project of an in-memory solution; <paramref name="ProjectReferences"/> names earlier projects.
/// </summary>
internal sealed record ProjectSpec(
    string Name,
    bool IsTest,
    IReadOnlyList<SourceFile> Files,
    string? EditorConfig = null,
    IReadOnlyList<string>? ProjectReferences = null,
    IReadOnlyList<MetadataReference>? References = null);
