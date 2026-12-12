using System.Net.Sockets;

namespace Probe;

public static class NetProbe
{
    public static bool Connect(int port)
    {
        using TcpClient client = new();
        try
        {
            client.Connect("127.0.0.1", port);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
