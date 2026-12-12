using System.Collections.Immutable;

namespace Sy11a.Test;

// One recorded Csc `References` item, normalised to an absolute path and its
// comma-separated Aliases metadata split into an ordered array (plan 0002 M3,
// T25b, R-081 / R-082). CscCompilationInputs.From produces one entry per
// recorded item; ProjectCompilations (T25b-2) uses the path as the file to
// load with MetadataReference.CreateFromFile and the aliases as
// MetadataReferenceProperties.Assembly.WithAliases when non-empty.
internal sealed record CscReference(string Path, ImmutableArray<string> Aliases);
