using System.Text;

namespace Sy11a.Arch.Pack;

// Token estimate for one rendered item, used by the cut engine to fill the
// budget. `ceil(bytes / 4)` of UTF-8 bytes is deterministic, has no
// dependency on a model tokenizer, and is close enough for "about 2k
// tokens" (case 0005 Q1, maintainer's acceptance).
internal static class PackTokenCounter
{
    public static int EstimateTokens(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length is 0)
        {
            return 0;
        }

        int bytes = Encoding.UTF8.GetByteCount(text);
        return (bytes + 3) / 4;
    }
}
