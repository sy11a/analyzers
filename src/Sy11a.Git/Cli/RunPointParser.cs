using Sy11a.Git.Rules;

namespace Sy11a.Git.Cli;

// The texts the `--point` option takes (case 0010 R-011): the caller names the
// point of the run's life with one of them.
internal static class RunPointParser
{
    public static bool TryParse(string? text, out GatePoint point)
    {
        switch (text)
        {
            case "pre-push":
                {
                    point = GatePoint.PrePush;
                    return true;
                }

            case "pre-create":
                {
                    point = GatePoint.PreCreate;
                    return true;
                }

            case "local-ci":
                {
                    point = GatePoint.LocalCi;
                    return true;
                }

            case "merge":
                {
                    point = GatePoint.Merge;
                    return true;
                }

            default:
                {
                    point = GatePoint.LocalCi;
                    return false;
                }
        }
    }
}
