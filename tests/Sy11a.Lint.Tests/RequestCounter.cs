using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Sy11a.Lint.Tests;

/// <summary>
/// A local HTTP listener that answers every request with 404 and counts them: a NuGet source that must never be asked.
/// </summary>
internal sealed class RequestCounter : IDisposable
{
    private readonly HttpListener _listener = new();
    private int _count;

    public RequestCounter()
    {
        using TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        Url = $"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/";
        _listener.Prefixes.Add(Url);
        _listener.Start();
        _ = AnswerAsync();
    }

    public string Url { get; }

    public int Count => Volatile.Read(ref _count);

    public void Dispose() => _listener.Close();

    // Ends by itself when the listener is closed.
    private async Task AnswerAsync()
    {
        while (_listener.IsListening)
        {
            try
            {
                HttpListenerContext context = await _listener.GetContextAsync();
                _ = Interlocked.Increment(ref _count);
                context.Response.StatusCode = 404;
                context.Response.Close();
            }
            catch (HttpListenerException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (InvalidOperationException)
            {
                return;
            }
        }
    }
}
