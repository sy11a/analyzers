using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Sy11a.Deps.Tests;

/// <summary>
/// A git remote on the loopback address, over https (0011 R-063): the scan's one network read asks the remote where its
/// default branch lives, and the gate's transport allows https alone (R-005), so a remote of the test's own is the only
/// honest way to answer that read. The server speaks git's smart http protocol — the advertisement of the bare repository
/// it holds, produced by <c>git http-backend</c>, the CGI git itself ships — over a certificate the test's own checkout
/// trusts through <c>http.sslCAInfo</c>. Nothing leaves the machine.
/// </summary>
/// <remarks>
/// The server runs on a thread of its own and answers one client at a time: the scan's read is one call, and the thread
/// ends when the server is disposed.
/// </remarks>
internal sealed class GitHttpServer : IDisposable
{
    // The content type of git's ref advertisement: the one answer the smart http protocol gives.
    private const string Advertisement = "application/x-git-upload-pack-advertisement";

    // The name of the repository the server holds, the one the url below names.
    private const string RepositoryName = "app.git";

    // The cap of the request head the server reads: a request is a few lines, and a client that sends more is not one.
    private const int MaxRequestBytes = 65536;

    private readonly TcpListener _listener;
    private readonly X509Certificate2 _certificate;
    private readonly RSA _key;
    private readonly string _projectRoot;
    private readonly string _execPath;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Thread _thread;

    /// <summary>
    /// A server over the bare repositories under <paramref name="projectRoot"/>, on the loopback address, with a certificate
    /// of its own written to <paramref name="certificateDirectory"/> — the file the checkout trusts.
    /// </summary>
    public GitHttpServer(string projectRoot, string certificateDirectory, string execPath)
    {
        _projectRoot = projectRoot;
        _execPath = execPath;
        _key = RSA.Create(2048);
        _certificate = CreateCertificate(_key);
        CertificatePath = Path.Combine(certificateDirectory, "git-http-ca.pem");
        File.WriteAllText(CertificatePath, _certificate.ExportCertificatePem());
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _thread = new Thread(() => Serve()) { IsBackground = true, Name = "sy11a-deps-git-http" };
        _thread.Start();
    }

    /// <summary>
    /// The port the server listens on.
    /// </summary>
    public int Port { get; }

    /// <summary>
    /// The certificate the checkout trusts through <c>http.sslCAInfo</c>.
    /// </summary>
    public string CertificatePath { get; }

    /// <summary>
    /// The url of the repository the server holds: the one the checkout's origin points at.
    /// </summary>
    public string Url => "https://127.0.0.1:" + Port.ToString(CultureInfo.InvariantCulture) + "/" + RepositoryName;

    /// <summary>
    /// The identity of the remote the server holds: the host and the path alone, the scheme and the <c>.git</c> suffix gone —
    /// the name the scan's document carries the remote by.
    /// </summary>
    public string Identity => "127.0.0.1:" + Port.ToString(CultureInfo.InvariantCulture) + "/" + RepositoryName[..^".git".Length];

    public void Dispose()
    {
        _stopping.Cancel();
        _listener.Stop();
        _listener.Dispose();
        _ = _thread.Join(TimeSpan.FromSeconds(5));
        _stopping.Dispose();
        _certificate.Dispose();
        _key.Dispose();
    }

    // The certificate of the server: its own root, with the loopback address as its name, so a checkout that trusts the
    // file trusts the server and nothing else. The key is the server's, so the handshake has something to answer with.
    private static X509Certificate2 CreateCertificate(RSA key)
    {
        SubjectAlternativeNameBuilder names = new();
        names.AddIpAddress(IPAddress.Loopback);
        CertificateRequest request = new("CN=sy11a-deps-test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(
            certificateAuthority: true,
            hasPathLengthConstraint: false,
            pathLengthConstraint: 0,
            critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            keyUsages: X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
            critical: true));
        request.CertificateExtensions.Add(names.Build());
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    // The loop of the server: one client at a time, each answered and dropped. A client that fails (a handshake the
    // certificate does not satisfy, a connection cut in the middle) is no answer and no crash: the next client is served.
    private void Serve()
    {
        while (!_stopping.IsCancellationRequested)
        {
            if (!AcceptOne())
            {
                return;
            }
        }
    }

    // One client: accepted, answered, dropped. False when the server stops.
    private bool AcceptOne()
    {
        TcpClient client;
        try
        {
            client = _listener.AcceptTcpClient();
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        catch (SocketException)
        {
            return false;
        }

        using (client)
        {
            try
            {
                Answer(client);
            }
            catch (IOException)
            {
            }
            catch (AuthenticationException)
            {
            }
            catch (Win32Exception)
            {
            }
        }

        return true;
    }

    // One client: the TLS handshake, the request, and the answer of git's own backend.
    private void Answer(TcpClient client)
    {
        using NetworkStream network = client.GetStream();
        using SslStream secure = new(network, leaveInnerStreamOpen: false);
        secure.AuthenticateAsServer(_certificate, clientCertificateRequired: false, checkCertificateRevocation: false);
        string? request = ReadRequest(secure);
        if (request is null)
        {
            return;
        }

        (string path, string query) = SplitRequest(request);
        (string status, string contentType, byte[] body) = Advertise(path, query);
        byte[] head = Encoding.ASCII.GetBytes(string.Concat(
            "HTTP/1.1 ",
            status,
            "\r\nContent-Type: ",
            contentType,
            "\r\nContent-Length: ",
            body.Length.ToString(CultureInfo.InvariantCulture),
            "\r\nCache-Control: no-cache\r\n\r\n"));
        secure.Write(head);
        secure.Write(body);
        secure.Flush();
    }

    // The request's head, read until the blank line that ends it: the one line the answer needs is its first.
    private static string? ReadRequest(Stream stream)
    {
        List<byte> bytes = [];
        byte[] chunk = new byte[4096];
        while (bytes.Count < MaxRequestBytes)
        {
            int read = stream.Read(chunk, 0, chunk.Length);
            if (read is 0)
            {
                break;
            }

            bytes.AddRange(chunk[..read]);
            string text = Encoding.ASCII.GetString([.. bytes]);
            if (text.Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                return text;
            }
        }

        return null;
    }

    // The path and the query of the request's first line.
    private static (string Path, string Query) SplitRequest(string request)
    {
        string line = request.Split("\r\n", 2)[0];
        string[] parts = line.Split(' ', 3);
        string target = parts.Length > 1 ? parts[1] : "/";
        int mark = target.IndexOf('?', StringComparison.Ordinal);
        return mark < 0 ? (target, string.Empty) : (target[..mark], target[(mark + 1)..]);
    }

    // The answer of git itself: `git http-backend` asked for the advertisement of the repository the path names, in the
    // CGI environment a web server would give it. The backend writes the headers and the body in one stream; the two are
    // split here.
    private (string Status, string ContentType, byte[] Body) Advertise(string path, string query)
    {
        ProcessStartInfo startInfo = new(Path.Combine(_execPath, "git-http-backend"))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        ClearGitVariables(startInfo);
        startInfo.Environment["GIT_PROJECT_ROOT"] = _projectRoot;
        startInfo.Environment["GIT_HTTP_EXPORT_ALL"] = "1";
        startInfo.Environment["GIT_EXEC_PATH"] = _execPath;
        startInfo.Environment["PATH_INFO"] = path;
        startInfo.Environment["QUERY_STRING"] = query;
        startInfo.Environment["REQUEST_METHOD"] = "GET";
        startInfo.Environment["REMOTE_ADDR"] = "127.0.0.1";
        startInfo.Environment["SERVER_NAME"] = "localhost";
        startInfo.Environment["SERVER_PORT"] = Port.ToString(CultureInfo.InvariantCulture);
        startInfo.Environment["SERVER_PROTOCOL"] = "HTTP/1.1";
        startInfo.Environment["SERVER_SOFTWARE"] = "sy11a-deps-test";
        startInfo.Environment["CONTENT_LENGTH"] = "0";

        using Process process = new() { StartInfo = startInfo };
        _ = process.Start();
        List<byte> bytes = [];
        byte[] chunk = new byte[8192];
        int read;
        while ((read = process.StandardOutput.BaseStream.Read(chunk, 0, chunk.Length)) > 0)
        {
            bytes.AddRange(chunk[..read]);
        }

        _ = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return Split([.. bytes]);
    }

    // The inherited GIT_* variables of the test host go: they would point the backend at another repository or another
    // object store. The keys are collected first and removed after: the dictionary is not edited while it is enumerated.
    // The CGI's own GIT_* variables are set after this, so they stay.
    private static void ClearGitVariables(ProcessStartInfo startInfo)
    {
        List<string> inherited = [];
        foreach (string key in startInfo.Environment.Keys)
        {
            if (key.StartsWith("GIT_", StringComparison.Ordinal))
            {
                inherited.Add(key);
            }
        }

        foreach (string key in inherited)
        {
            _ = startInfo.Environment.Remove(key);
        }
    }

    // The backend's answer: its headers and its body, and the status and the content type the headers name.
    private static (string Status, string ContentType, byte[] Body) Split(byte[] output)
    {
        int head = IndexOfBlankLine(output);
        if (head < 0)
        {
            return ("404 Not Found", "text/plain", output);
        }

        string headers = Encoding.Latin1.GetString(output, 0, head);
        byte[] body = output[head..];
        string status = "200 OK";
        string contentType = Advertisement;
        foreach (string line in headers.Split('\n'))
        {
            string text = line.Trim('\r');
            if (text.StartsWith("Status:", StringComparison.Ordinal))
            {
                status = text["Status:".Length..].Trim();
            }
            else if (text.StartsWith("Content-Type:", StringComparison.Ordinal))
            {
                contentType = text["Content-Type:".Length..].Trim();
            }
        }

        return (status, contentType, body);
    }

    // The end of the header block: the first blank line, in either line ending.
    private static int IndexOfBlankLine(byte[] output)
    {
        for (int i = 0; i + 3 < output.Length; i++)
        {
            if (output[i] == (byte)'\r' && output[i + 1] == (byte)'\n' && output[i + 2] == (byte)'\r' && output[i + 3] == (byte)'\n')
            {
                return i + 4;
            }
        }

        for (int i = 0; i + 1 < output.Length; i++)
        {
            if (output[i] == (byte)'\n' && output[i + 1] == (byte)'\n')
            {
                return i + 2;
            }
        }

        return -1;
    }
}
