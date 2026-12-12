using System.Text;

namespace Sy11a.Lint.Cli.Profile;

// The one strict UTF-8 encoding the profile overlay writer and the
// profile package reader share: no BOM, `throwOnInvalidBytes: true`
// so the first invalid byte the decoder sees surfaces as a
// `DecoderFallbackException` (and the first lone surrogate the encoder
// sees as an `EncoderFallbackException`). Both call sites catch the
// exception they can throw and route it to a `ProfileProblemIds.Profile`
// problem. One instance, not one per type, so a future change to the
// encoding rule is a single edit.
internal static class StrictUtf8
{
    internal static readonly UTF8Encoding Instance = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);
}