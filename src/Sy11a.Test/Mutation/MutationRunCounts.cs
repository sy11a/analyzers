using System.Runtime.InteropServices;

namespace Sy11a.Test.Mutation;

// Per-run status counts and the mutation score (case 0002 M4, R-090).
// Pure; the score is null when the denominator is 0.
internal static class MutationRunCounts
{
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct StatusCounts(int Killed, int Survived, int NoCoverage, int Timeout);

    public static StatusCounts ByStatus(IReadOnlyList<MutantResult> mutants)
    {
        ArgumentNullException.ThrowIfNull(mutants);

        int killed = 0;
        int survived = 0;
        int noCoverage = 0;
        int timeout = 0;
        foreach (MutantResult mutant in mutants)
        {
            switch (mutant.Status)
            {
                case MutantStatus.Killed:
                    {
                        killed++;
                        break;
                    }

                case MutantStatus.Survived:
                    {
                        survived++;
                        break;
                    }

                case MutantStatus.NoCoverage:
                    {
                        noCoverage++;
                        break;
                    }

                case MutantStatus.Timeout:
                    {
                        timeout++;
                        break;
                    }
            }
        }

        return new StatusCounts(killed, survived, noCoverage, timeout);
    }

    // (killed + timeout) / (killed + timeout + survived + noCoverage);
    // null when the denominator is 0.
    public static double? Score(int killed, int timeout, int survived, int noCoverage)
    {
        int denominator = killed + timeout + survived + noCoverage;
        if (denominator is 0)
        {
            return null;
        }

        return (double)(killed + timeout) / denominator;
    }
}
