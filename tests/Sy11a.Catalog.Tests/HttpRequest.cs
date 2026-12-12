using System.Globalization;
using System.Text;

namespace Sy11a.Catalog.Tests;

/// <summary>
/// One HTTP/1.1 request as <see cref="HttpsGitServer"/> reads it: the request line, the headers, and the body by its
/// Content-Length or in chunks. An <c>Expect: 100-continue</c> is answered before the body is read.
/// </summary>
internal sealed class HttpRequest
{
    private readonly Dictionary<string, string> _headers;

    private HttpRequest(string method, string path, string query, Dictionary<string, string> headers, byte[] body)
    {
        Method = method;
        Path = path;
        Query = query;
        _headers = headers;
        Body = body;
    }

    public string Method { get; }

    public string Path { get; }

    public string Query { get; }

    public byte[] Body { get; }

    public string? Header(string name) => _headers.TryGetValue(name, out string? value) ? value : null;

    /// <summary>
    /// Reads one request, or answers null when the client closed the connection before a whole request line came.
    /// </summary>
    public static HttpRequest? Read(Stream stream, int maxHeaderBytes)
    {
        string? requestLine = ReadLine(stream, maxHeaderBytes);
        if (string.IsNullOrEmpty(requestLine))
        {
            return null;
        }

        string[] parts = requestLine.Split(' ');
        if (parts.Length is not 3)
        {
            return null;
        }

        Dictionary<string, string> headers = [with(StringComparer.OrdinalIgnoreCase)];
        for (string? line = ReadLine(stream, maxHeaderBytes);
            !string.IsNullOrEmpty(line);
            line = ReadLine(stream, maxHeaderBytes))
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }
        }

        if (headers.TryGetValue("Expect", out string? expect) && expect.Equals("100-continue", StringComparison.OrdinalIgnoreCase))
        {
            stream.Write(Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n"));
            stream.Flush();
        }

        byte[] body = ReadBody(stream, headers, maxHeaderBytes);
        string target = parts[1];
        int question = target.IndexOf('?', StringComparison.Ordinal);
        return question < 0
            ? new HttpRequest(parts[0], target, string.Empty, headers, body)
            : new HttpRequest(parts[0], target[..question], target[(question + 1)..], headers, body);
    }

    private static byte[] ReadBody(Stream stream, Dictionary<string, string> headers, int maxLineBytes)
    {
        if (headers.TryGetValue("Transfer-Encoding", out string? encoding) && encoding.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            using MemoryStream body = new();
            while (true)
            {
                string sizeLine = ReadLine(stream, maxLineBytes) ?? string.Empty;
                int extension = sizeLine.IndexOf(';', StringComparison.Ordinal);
                int size = int.Parse(extension < 0 ? sizeLine : sizeLine[..extension], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                if (size is 0)
                {
                    // The trailer section, up to its empty line.
                    while (!string.IsNullOrEmpty(ReadLine(stream, maxLineBytes)))
                    {
                    }

                    return body.ToArray();
                }

                byte[] chunk = new byte[size];
                stream.ReadExactly(chunk);
                body.Write(chunk);
                _ = ReadLine(stream, maxLineBytes);
            }
        }

        if (headers.TryGetValue("Content-Length", out string? length))
        {
            byte[] body = new byte[int.Parse(length, NumberStyles.None, CultureInfo.InvariantCulture)];
            stream.ReadExactly(body);
            return body;
        }

        return [];
    }

    // One CRLF-terminated line, byte by byte (the requests are small), without its line end; null at the end of the
    // stream before any byte.
    private static string? ReadLine(Stream stream, int maxBytes)
    {
        List<byte> line = [];
        while (line.Count < maxBytes)
        {
            int read = stream.ReadByte();
            if (read < 0)
            {
                return line.Count is 0 ? null : Encoding.ASCII.GetString([.. line]);
            }

            if (read is '\n')
            {
                if (line.Count > 0 && line[^1] is (byte)'\r')
                {
                    line.RemoveAt(line.Count - 1);
                }

                return Encoding.ASCII.GetString([.. line]);
            }

            line.Add((byte)read);
        }

        throw new IOException("an HTTP header line is longer than the server reads");
    }
}
