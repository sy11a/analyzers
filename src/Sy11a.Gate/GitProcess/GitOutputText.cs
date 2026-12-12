using System.Text;

namespace Sy11a.Gate.GitProcess;

// The one decode of a git's bytes (opus batch 92985711 fold): UTF-8
// with a replacement for a byte that is not one, and a byte order mark
// consumed, the way a file reader drops it. The stderr of a run
// (GitStderrSanitiser) and the stdout a caller reads as one whole
// answer (the docs client's GitCli.DecodeUtf8) are the text of the same
// git, so they drop the same mark the same way - the rule lives here
// once. Public for the callers outside this assembly that read a git's
// text.
public static class GitOutputText
{
    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> body = bytes;
        if (body.Length >= 3 && body[0] is 0xEF && body[1] is 0xBB && body[2] is 0xBF)
        {
            body = body[3..];
        }

        return Encoding.UTF8.GetString(body);
    }
}
