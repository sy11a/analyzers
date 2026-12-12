namespace Sy11a.Gate.ProcessTests;

// The folder modes the #1426 trust rows plant (the owner-chain and contents checks of a packages root outside $HOME),
// shared by the arch rows here and the lint's walk rows in Sy11a.Lint.Tests (linked, not copied: SYA1201).
internal static class UnixTrustModes
{
    public const UnixFileMode UserOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    public const UnixFileMode EveryAccountCanWrite = UserOnly
        | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    public const UnixFileMode GroupCanWrite = UserOnly | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute;
}
