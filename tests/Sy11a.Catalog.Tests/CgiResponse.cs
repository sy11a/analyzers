using System.Globalization;
using System.Text;

namespace Sy11a.Catalog.Tests;

/// <summary>
/// The output of a CGI program (its headers, an empty line, its body) as an HTTP/1.1 response: the CGI <c>Status</c>
/// header becomes the status line (200 when there is none), the other headers are passed on, and the response closes
/// the connection and says its length.
/// </summary>
internal static class CgiResponse
{
    public static byte[] ToHttp(byte[] cgiOutput)
    {
        (int headerEnd, int bodyStart) = FindHeaderEnd(cgiOutput);
        string status = "200 OK";
        StringBuilder head = new();
        foreach (string line in Encoding.ASCII.GetString(cgiOutput, 0, headerEnd).Split('\n'))
        {
            string header = line.TrimEnd('\r');
            if (header.Length is 0)
            {
                continue;
            }

            if (header.StartsWith("Status:", StringComparison.OrdinalIgnoreCase))
            {
                status = header["Status:".Length..].Trim();
                continue;
            }

            _ = head.Append(header).Append("\r\n");
        }

        byte[] body = cgiOutput[bodyStart..];
        string response = string.Create(
            CultureInfo.InvariantCulture,
            $"HTTP/1.1 {status}\r\n{head}Content-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        return [.. Encoding.ASCII.GetBytes(response), .. body];
    }

    // The end of the CGI headers: the first empty line, CRLF or bare LF. No empty line means no headers at all.
    private static (int HeaderEnd, int BodyStart) FindHeaderEnd(byte[] output)
    {
        for (int i = 0; i + 1 < output.Length; i++)
        {
            if (output[i] is (byte)'\n' && output[i + 1] is (byte)'\n')
            {
                return (i, i + 2);
            }

            if (i + 3 < output.Length && output[i] is (byte)'\r' && output[i + 1] is (byte)'\n' && output[i + 2] is (byte)'\r' && output[i + 3] is (byte)'\n')
            {
                return (i, i + 4);
            }
        }

        return (0, 0);
    }
}
