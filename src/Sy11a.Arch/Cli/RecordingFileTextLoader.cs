using Microsoft.CodeAnalysis;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// The file-backed text loader of a rebuilt document (#1369 S2b): Roslyn's
// FileTextLoader (the encoding detection MSBuildWorkspace's documents get),
// reading the validated path lazily, with every failure recorded in the
// rebuild's RebuildReadFailures before Roslyn swallows it.
internal sealed class RecordingFileTextLoader : TextLoader
{
    private readonly FileTextLoader _inner;
    private readonly string _path;
    private readonly RebuildReadFailures _failures;

    public RecordingFileTextLoader(string path, RebuildReadFailures failures)
    {
        _inner = new FileTextLoader(path, defaultEncoding: null);
        _path = path;
        _failures = failures;
    }

    public override async Task<TextAndVersion> LoadTextAndVersionAsync(LoadTextOptions options, CancellationToken cancellationToken)
    {
        try
        {
            return await _inner.LoadTextAndVersionAsync(options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _failures.Add(_path, $"could not read {ShownText.Neutralise(_path)}: {ShownText.Neutralise(ex.Message)}");
            throw;
        }
    }
}
