namespace Sy11a.Lint.Tests;

/// <summary>
/// A real .nupkg from the NuGet cache and the analyzer dll entry the tests extract from it.
/// </summary>
public sealed record RealPackage(string Id, string Version, string Nupkg, string EntryPath);
