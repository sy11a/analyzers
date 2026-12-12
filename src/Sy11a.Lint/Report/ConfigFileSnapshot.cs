using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Sy11a.Lint.Report;

// Per issue #572: the lines and text held here come from the same bytes the
// scan-time trust check hashed, so a config file swapped between that read and the
// report scan cannot be scanned with bytes nobody hash-checked. Per #591 the
// SHA-256 of those bytes is held too, so a trust decision that compares a file
// against a pinned hash decides on the bytes the scan-time trust check read (in
// dotnet mode the compile-time hash ties them to the compiler's) instead of a later
// disk read. The snapshot is filled by the trust check (one read per file) and
// only read here.
internal sealed class ConfigFileSnapshot
{
    private readonly Dictionary<string, string[]> _lines = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, string> _texts = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, string> _hashes = [with(StringComparer.Ordinal)];

    // Decodes the bytes twice, once the way File.ReadAllLines decodes them (UTF-8
    // with byte-order-mark detection, every line break form the StreamReader
    // recognizes, and no trailing empty line for a final break) and once the way
    // File.ReadAllText decodes them, because the readers want the lines and the
    // whole text of the same file. Re-adding a path replaces all three.
    public void Add(string path, byte[] content)
    {
        _lines[path] = DecodeLines(content);
        _texts[path] = DecodeText(content);
        _hashes[path] = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
    }

    public bool TryGetLines(string path, [NotNullWhen(true)] out string[]? lines) =>
        _lines.TryGetValue(path, out lines);

    public bool TryGetText(string path, [NotNullWhen(true)] out string? text) =>
        _texts.TryGetValue(path, out text);

    // The lower-case hex SHA-256 of the very bytes Add decoded, the same form
    // FileSha256 produces; false for a path nobody added (#591).
    public bool TryGetHash(string path, [NotNullWhen(true)] out string? hash) =>
        _hashes.TryGetValue(path, out hash);

    private static string[] DecodeLines(byte[] content)
    {
        using MemoryStream stream = new(content);
        using StreamReader reader = new(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

        List<string> lines = [];
        while (reader.ReadLine() is { } line)
        {
            lines.Add(line);
        }

        return [.. lines];
    }

    // Exactly what File.ReadAllText returns for the same bytes: UTF-8 with
    // byte-order-mark detection and the line breaks left as they are.
    private static string DecodeText(byte[] content)
    {
        using MemoryStream stream = new(content);
        using StreamReader reader = new(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}