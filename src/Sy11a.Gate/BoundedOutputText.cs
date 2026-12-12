using System.Globalization;
using System.Text;

namespace Sy11a.Gate;

// The captured output of a BuildProcess child, bounded (#1369 review minor
// 2): a child that writes without end - repository code runs in every
// restore, build and load child - can no longer grow the parent's memory
// without bound. The text keeps its HEAD (the first HeadChars) and its TAIL
// (the last TailChars), and between them one marker line saying how many
// characters were dropped. The callers need exactly those two ends:
// ThrowIfSandboxDidNotStart and the restore's first error line read the
// head, and every failure message quotes the tail (OutputTail, the
// classifier's last 20 lines). Output up to HeadChars + TailChars is kept
// whole and unchanged, as before.
//
// Not thread-safe; OutputCapture appends under its lock.
internal sealed class BoundedOutputText
{
    internal const int HeadChars = 64 * 1024;

    internal const int TailChars = 1024 * 1024;

    private readonly int _headChars;
    private readonly int _tailChars;
    private readonly StringBuilder _head = new();
    private readonly StringBuilder _tail = new();
    private long _dropped;

    public BoundedOutputText()
        : this(HeadChars, TailChars)
    {
    }

    internal BoundedOutputText(int headChars, int tailChars)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(headChars);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tailChars);
        _headChars = headChars;
        _tailChars = tailChars;
    }

    public void Append(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        int toHead = Math.Min(text.Length, _headChars - _head.Length);
        if (toHead > 0)
        {
            _ = _head.Append(text, 0, toHead);
        }

        if (toHead == text.Length)
        {
            return;
        }

        _ = _tail.Append(text, toHead, text.Length - toHead);

        // The tail is trimmed once it holds twice its bound, so a long run of
        // small chunks costs amortised linear time, never a copy per chunk.
        if (_tail.Length <= 2 * _tailChars)
        {
            return;
        }

        int excess = _tail.Length - _tailChars;
        _ = _tail.Remove(0, excess);
        _dropped += excess;
    }

    public override string ToString()
    {
        long dropped = _dropped + Math.Max(0, _tail.Length - _tailChars);
        if (dropped is 0)
        {
            return string.Concat(_head.ToString(), _tail.ToString());
        }

        int start = _tail.Length - _tailChars;
        string marker = string.Create(CultureInfo.InvariantCulture, $"{Environment.NewLine}[... {dropped} characters of the output dropped ...]{Environment.NewLine}");
        return string.Concat(_head.ToString(), marker, _tail.ToString(start, _tailChars));
    }
}
