namespace Sy11a.Gate.Verdicts;

// A workspace condition that means the operator's verdicts.yaml is broken:
// a YAML syntax error, an unknown key, a missing required key, a malformed
// hash or date, a duplicate (rule, symbol) pair, or a duplicate key inside
// one mapping. Callers report it as the SY-WORKSPACE problem (case 0006
// R-080) and exit 2, the same way a malformed gate.json is.
public sealed class VerdictFileException : Exception
{
    public VerdictFileException()
    {
    }

    public VerdictFileException(string message)
        : base(message)
    {
    }

    public VerdictFileException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}