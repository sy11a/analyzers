using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// A Unix socket listening at a path, checked on the host before a row asserts it absent inside a sandbox: the path fits
/// <c>sun_path</c>, the socket file exists, and a client connects to it, so no row passes on a socket that was never made.
/// The caller disposes the listener. Linked into Sy11a.Test.ProcessTests (#1485: the small tier's home tmpfs rows).
/// </summary>
[UnsupportedOSPlatform("windows")]
internal static class ListeningUnixSocket
{
    // The longest path a Unix socket address holds (sun_path, NUL included).
    private const int SocketPathLimit = 108;

    public static Socket ListenAt(string path)
    {
        Assert.True(Encoding.UTF8.GetByteCount(path) < SocketPathLimit, "the socket path is too long for sun_path, so no socket would be made: " + path);
        Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(path));
            listener.Listen();
            Assert.True(Path.Exists(path), "the host has no socket file at " + path);
            using Socket client = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            client.Connect(new UnixDomainSocketEndPoint(path));
            Assert.True(client.Connected, "the host cannot connect to " + path);
            return listener;
        }
        catch
        {
            listener.Dispose();
            throw;
        }
    }
}
