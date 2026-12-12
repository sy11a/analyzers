namespace Sy11a.Arch.Cli;

// One target of a load request (#1369 S2b): the resolved .sln/.slnx/.slnf or
// project file, the absolute path the child writes its result to, and the
// nonce that result must carry (LoadResultReader).
internal sealed record LoadRequestTarget(string EntryFile, string ResultFile, string Nonce);
