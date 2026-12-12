namespace Sy11a.Lint.Tests;

/// <summary>
/// A packed analyzer feed: the folder, the one nupkg in it, its version and the hash manifest of the analyzer
/// assemblies inside (one <c>name sha256</c> line per assembly).
/// <see cref="PackedByThisCall"/> is <see langword="false"/> when the feed was already ready (the marker was there).
/// </summary>
internal sealed record PackedFeed(string Directory, string PackagePath, string Version, string AssemblyManifest, bool PackedByThisCall);
