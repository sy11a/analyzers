namespace Sy11a.Gate;

public sealed record BuildProcessResult(int ExitCode, string Output)
{
    public bool Succeeded => ExitCode is 0;
}
