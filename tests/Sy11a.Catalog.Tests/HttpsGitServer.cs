using System.Collections.Concurrent;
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

namespace Sy11a.Catalog.Tests;

/// <summary>
/// A loopback https git host for the corpus fetch (#933): <c>git http-backend</c>, run as a CGI program per request, behind
/// a TLS listener on <c>127.0.0.1</c> with a certificate signed by a test CA made for this server alone. The CA's PEM file
/// is written where the caller says; a git trusts it through its own <c>http.sslCAInfo</c>, never through a switch of the
/// gate. Every bare repository below the project root is served (<c>GIT_HTTP_EXPORT_ALL</c>), for the fetch as well as the
/// ref advertisement (Sy11a.Deps.Tests' GitHttpServer answers the advertisement alone); a path below <c>/auth/</c> answers
/// 401, so a fetch there needs credentials. The server keeps the path of every request it was asked for.
/// </summary>
/// <remarks>
/// The shape of Sy11a.Deps.Tests' GitHttpServer: one thread of its own answers one client at a time (a git fetch sends
/// its requests one after another), and disposal stops the listener — the port is free again — and joins the thread. A
/// backend that outlives its timeout is killed.
/// </remarks>
internal sealed class HttpsGitServer : IDisposable
{
    private const int MaxHeaderBytes = 64 * 1024;

    private static readonly TimeSpan _backendTimeout = TimeSpan.FromSeconds(60);

    private readonly string _projectRoot;

    private readonly X509Certificate2 _certificate;

    private readonly TcpListener _listener;

    private readonly CancellationTokenSource _stopping = new();

    private readonly ConcurrentQueue<string> _requestedPaths = new();

    private readonly Thread _thread;

    private HttpsGitServer(string projectRoot, X509Certificate2 certificate)
    {
        _projectRoot = projectRoot;
        _certificate = certificate;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _thread = new Thread(() => Serve()) { IsBackground = true, Name = "sy11a-catalog-git-https" };
        _thread.Start();
    }

    public int Port { get; }

    /// <summary>
    /// Gets the path of every request, in the order the requests came.
    /// </summary>
    public IReadOnlyList<string> RequestedPaths => [.. _requestedPaths];

    /// <summary>
    /// Starts a server for the bare repositories below <paramref name="projectRoot"/> and writes its test CA to
    /// <paramref name="caFile"/>.
    /// </summary>
    public static HttpsGitServer Start(string projectRoot, string caFile)
    {
        X509Certificate2 certificate = CreateServerCertificate(caFile);
        try
        {
            return new HttpsGitServer(projectRoot, certificate);
        }
        catch
        {
            certificate.Dispose();
            throw;
        }
    }

    public string UrlOf(string repository) => string.Create(CultureInfo.InvariantCulture, $"https://127.0.0.1:{Port}/{repository}");

    public void Dispose()
    {
        _stopping.Cancel();
        _listener.Stop();
        _listener.Dispose();
        _ = _thread.Join(TimeSpan.FromSeconds(70));
        _stopping.Dispose();
        _certificate.Dispose();
    }

    // A CA (key cert sign only) and a server certificate it signs, for 127.0.0.1 and localhost, valid for two hours. The
    // CA's private key never leaves this method; the server's key goes into the returned certificate.
    private static X509Certificate2 CreateServerCertificate(string caFile)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using ECDsa caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        CertificateRequest caRequest = new("CN=sy11a corpus fetch test CA", caKey, HashAlgorithmName.SHA256);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
        caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, critical: true));
        caRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caRequest.PublicKey, critical: false));
        using X509Certificate2 ca = caRequest.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(2));
        File.WriteAllText(caFile, ca.ExportCertificatePem());

        using ECDsa serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        CertificateRequest serverRequest = new("CN=127.0.0.1", serverKey, HashAlgorithmName.SHA256);
        serverRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
        serverRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        serverRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], critical: false));
        SubjectAlternativeNameBuilder names = new();
        names.AddIpAddress(IPAddress.Loopback);
        names.AddDnsName("localhost");
        serverRequest.CertificateExtensions.Add(names.Build());
        serverRequest.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca, includeKeyIdentifier: true, includeIssuerAndSerial: false));
        byte[] serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;
        using X509Certificate2 server = serverRequest.Create(ca, now.AddMinutes(-5), now.AddHours(2), serial);
        using X509Certificate2 withKey = server.CopyWithPrivateKey(serverKey);
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), password: null);
    }

    private void Serve()
    {
        while (!_stopping.IsCancellationRequested && AcceptOne())
        {
        }
    }

    // One client: accepted, answered, dropped. False when the server stops. A client that fails (a handshake it refused, a
    // connection cut in the middle) is no answer and no crash: the next client is served.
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

    // One request per connection, answered with Connection: close and a Content-Length, so the client knows where the
    // response ends.
    private void Answer(TcpClient client)
    {
        using NetworkStream network = client.GetStream();
        using SslStream secure = new(network, leaveInnerStreamOpen: false);
        secure.AuthenticateAsServer(_certificate, clientCertificateRequired: false, checkCertificateRevocation: false);
        HttpRequest? request = HttpRequest.Read(secure, MaxHeaderBytes);
        if (request is null)
        {
            return;
        }

        _requestedPaths.Enqueue(request.Path);
        byte[] response = request.Path.StartsWith("/auth/", StringComparison.Ordinal)
            ? Encoding.ASCII.GetBytes("HTTP/1.1 401 Unauthorized\r\nWWW-Authenticate: Basic realm=\"sy11a\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n")
            : RunBackend(request);
        secure.Write(response);
        secure.Flush();
    }

    // git http-backend as a CGI program: the request's method, path, query and headers as the CGI variables, the body
    // on stdin, the CGI headers and body on stdout, turned into an HTTP/1.1 response. The request bodies of a fetch are
    // small, so the body goes in whole before the output is read; stderr is drained by its event so it never fills.
    private byte[] RunBackend(HttpRequest request)
    {
        ProcessStartInfo startInfo = new("git")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("http-backend");
        ClearGitVariables(startInfo);
        startInfo.Environment["GIT_PROJECT_ROOT"] = _projectRoot;
        startInfo.Environment["GIT_HTTP_EXPORT_ALL"] = "1";
        startInfo.Environment["REQUEST_METHOD"] = request.Method;
        startInfo.Environment["PATH_INFO"] = request.Path;
        startInfo.Environment["QUERY_STRING"] = request.Query;
        startInfo.Environment["CONTENT_TYPE"] = request.Header("Content-Type") ?? string.Empty;
        startInfo.Environment["CONTENT_LENGTH"] = request.Body.Length.ToString(CultureInfo.InvariantCulture);
        startInfo.Environment["REMOTE_ADDR"] = "127.0.0.1";
        startInfo.Environment["SERVER_PROTOCOL"] = "HTTP/1.1";
        SetFromHeader(startInfo, "GIT_PROTOCOL", request.Header("Git-Protocol"));
        SetFromHeader(startInfo, "HTTP_CONTENT_ENCODING", request.Header("Content-Encoding"));

        using Process backend = new() { StartInfo = startInfo };
        backend.ErrorDataReceived += (_, _) => { };
        _ = backend.Start();
        backend.BeginErrorReadLine();
        try
        {
            backend.StandardInput.BaseStream.Write(request.Body);
            backend.StandardInput.Close();
            using MemoryStream output = new();
            backend.StandardOutput.BaseStream.CopyTo(output);
            if (!backend.WaitForExit(_backendTimeout))
            {
                throw new IOException("git http-backend did not end");
            }

            return CgiResponse.ToHttp(output.ToArray());
        }
        finally
        {
            if (!backend.HasExited)
            {
                backend.Kill(entireProcessTree: true);
            }
        }
    }

    // The inherited GIT_* variables of the test host go: they would point the backend at another repository or another
    // object store. The CGI's own GIT_* variables are set after this, so they stay.
    private static void ClearGitVariables(ProcessStartInfo startInfo)
    {
        foreach (string key in startInfo.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.Ordinal)).ToList())
        {
            _ = startInfo.Environment.Remove(key);
        }
    }

    private static void SetFromHeader(ProcessStartInfo startInfo, string variable, string? value)
    {
        if (value is null)
        {
            return;
        }

        startInfo.Environment[variable] = value;
    }
}
