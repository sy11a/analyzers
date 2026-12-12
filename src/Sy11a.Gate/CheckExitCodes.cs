namespace Sy11a.Gate;

public static class CheckExitCodes
{
    public const int Clean = 0;
    public const int Findings = 1;
    public const int ToolFailure = 2;

    public static int For(CheckStatus status)
    {
        return status switch
        {
            CheckStatus.Clean => Clean,
            CheckStatus.NothingAffected => Clean,
            CheckStatus.Findings => Findings,
            CheckStatus.Error => ToolFailure,
            _ => ToolFailure,
        };
    }
}