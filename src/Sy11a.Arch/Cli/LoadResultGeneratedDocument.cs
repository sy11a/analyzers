namespace Sy11a.Arch.Cli;

// One source-generated document the child's compilation produced (#1369
// S2b, #1377): Generator is "<assembly>|<type>", the generator's identity;
// the parent replays (Generator, HintName, Text) through
// GeneratorReplayReference and runs no generator itself.
internal sealed record LoadResultGeneratedDocument(string Generator, string HintName, string Text);
