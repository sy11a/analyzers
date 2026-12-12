using System.Security.Cryptography;

namespace Sy11a.Lint.Report;

// The one SHA-256-of-a-file helper of the trust checks (#518); null means
// unreadable, and callers compare with string.Equals against a known hash, so
// null never matches.
internal static class FileSha256
{
    internal static string? ComputeOrNull(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            byte[] hash = SHA256.HashData(stream);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }
}