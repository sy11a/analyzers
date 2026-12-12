using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// An in-memory <c>AdditionalFile</c>, the way the compiler hands the manifest to the analyzer.
/// </summary>
internal sealed class ManifestFile : AdditionalText
{
    private readonly string _path;
    private readonly string _text;

    public ManifestFile(string path, string text)
    {
        _path = path;
        _text = text;
    }

    public override string Path => _path;

    public override SourceText? GetText(CancellationToken cancellationToken = default) => SourceText.From(_text);
}
