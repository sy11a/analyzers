using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Sy11a.Arch.Cli;

// An AnalyzerConfigOptionsProvider that decorates an inner provider with
// `build_property.Sy11aProfileMode = true` for the profile-mode signal
// `InitSelfCheck` and any future profile-mode command need to thread into
// the in-process DependencyAnalyzer run (case 0006 R-050a last paragraph).
// The signal is the same one InjectFileWriter writes into the inject's
// generated props file (`<Sy11aProfileMode>true</Sy11aProfileMode>` plus a
// `<CompilerVisibleProperty Include="Sy11aProfileMode" />`), so the
// DependencyAnalyzer reads it as a build_property (the same global-option
// shape the inject produces). Anything other than "true" (case-insensitive)
// is normal mode (spec: "Anything other than `true` (case-insensitive) =
// normal mode.").
internal static class ProfileModeOptionsProvider
{
    public static AnalyzerConfigOptionsProvider Wrap(AnalyzerConfigOptionsProvider? inner, bool profileMode)
    {
        AnalyzerConfigOptionsProvider underlying = inner ?? new EmptyOptionsProvider();
        return profileMode
            ? new Overlay(underlying)
            : underlying;
    }

    private sealed class Overlay(AnalyzerConfigOptionsProvider inner) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new OverlayOptions(inner.GlobalOptions);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new OverlayOptions(inner.GetOptions(tree));

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => new OverlayOptions(inner.GetOptions(textFile));

        private sealed class OverlayOptions(AnalyzerConfigOptions inner) : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value)
            {
                if (string.Equals(key, "build_property.Sy11aProfileMode", StringComparison.Ordinal))
                {
                    value = "true";
                    return true;
                }

                return inner.TryGetValue(key, out value);
            }
        }
    }

    private sealed class EmptyOptionsProvider : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new EmptyOptions();

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;

        private sealed class EmptyOptions : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value)
            {
                value = null;
                return false;
            }
        }
    }
}