using System.Runtime.Versioning;
using System.Text;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// A shell script that stays open for writing until the returned stream is disposed: while it is open, exec of it fails with
/// a real ETXTBSY (errno 26), the shape a child forked by another thread gives a just-written launcher. A start site called
/// without awaiting runs synchronously up to its first start attempt (ProcessStartRetry awaits nothing before its first
/// delay), so that attempt has failed by the time the call returns; the row disposes the writer after that, and the retry
/// finds the file free. Linked into the test projects whose start sites take the shared retry (#1222).
/// </summary>
[UnsupportedOSPlatform("windows")]
internal static class BusyExecutable
{
    public static FileStream Create(string directory, string name, string body, out string path)
    {
        path = Path.Combine(directory, name);
        FileStream writer = new(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        try
        {
            writer.Write(Encoding.UTF8.GetBytes("#!/bin/sh\n" + body + "\n"));
            writer.Flush();
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return writer;
        }
        catch
        {
            writer.Dispose();
            throw;
        }
    }
}
