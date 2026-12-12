using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Sy11a.Arch.GeneratorReplay;

// The replay generator of sy11a-arch's rebuilt Solution (#1369 S2b, #1377):
// it adds the (hint, text) pairs the sandboxed load child recorded for one
// project as post-initialization sources, and reads nothing of the
// compilation, so its output is the recorded output whatever the
// compilation holds. The generators of the repository and its packages ran
// in the child only; this is the one generator the gate's process runs.
//
// Roslyn creates the instance (AnalyzerFileReference, through the tool's own
// loader); the tool then hands it its project's sources once, before the
// project is compiled. An instance that was never loaded emits nothing,
// which the tool's rebuild refuses (fewer generated documents than
// recorded), never a silent loss.
[Generator(LanguageNames.CSharp)]
public sealed class ReplayGenerator : IIncrementalGenerator
{
    private readonly object _gate = new();
    private IReadOnlyList<KeyValuePair<string, string>>? _sources;

    // The project's recorded sources, hint name to text; the same list may
    // be handed again, another list is a programming error.
    public void Load(IReadOnlyList<KeyValuePair<string, string>> sources)
    {
        if (sources is null)
        {
            throw new ArgumentNullException(nameof(sources));
        }

        lock (_gate)
        {
            if (_sources is not null && !ReferenceEquals(_sources, sources))
            {
                throw new InvalidOperationException("the replay generator was loaded with the sources of another project (#1369)");
            }

            _sources = sources;
        }
    }

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IReadOnlyList<KeyValuePair<string, string>> sources;
        lock (_gate)
        {
            sources = _sources ?? [];
        }

        context.RegisterPostInitializationOutput(output =>
        {
            foreach (KeyValuePair<string, string> source in sources)
            {
                output.AddSource(source.Key, SourceText.From(source.Value, Encoding.UTF8));
            }
        });
    }
}
