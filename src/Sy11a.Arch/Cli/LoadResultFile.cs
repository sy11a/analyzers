using Sy11a.Gate;
using Sy11a.Gate.FileTree;

namespace Sy11a.Arch.Cli;

// The read of the load result file (#1369 S2b, plan section 1.3). It runs
// only after the child exited: bwrap's PID namespace is gone with it, so no
// repository process is left to swap the file. The child's run directory is
// the untrusted tree, and the read is the gate's link-safe one
// (TreeFileRead): a link on the way or at the file, a FIFO, a device, a
// directory, a second hard link and a file past MaxFileBytes are refused
// before the file is opened, a swap between the check and the open is
// refused as changed, and missing or empty is refused too. Every refusal is
// SY-SANDBOX: the child did not deliver a valid answer.
//
// Off Linux (ruling Q1: the same child runs unsandboxed there) the
// descriptor read does not exist; the file is read by path with the same
// refusals the host can check (a link, not a file, the size).
internal static class LoadResultFile
{
    public static byte[] Read(string resultPath, string runDirectory)
    {
        byte[] bytes = OperatingSystem.IsLinux() ? ReadOnLinux(resultPath, runDirectory) : ReadByPath(resultPath);
        if (bytes.Length is 0)
        {
            throw LoadResultRefusedException.Sandbox("the result file is empty");
        }

        return bytes;
    }

    private static byte[] ReadOnLinux(string resultPath, string runDirectory)
    {
        TreeFileReadResult read = TreeFileRead.ReadRegular(resultPath, runDirectory, LoadResultBounds.MaxFileBytes);
        if (read.Kind is not TreeFileReadKind.Read)
        {
            throw LoadResultRefusedException.Sandbox($"the result file {ShownText.Neutralise(resultPath)} was not read: {ShownText.Neutralise(read.RefusalReason(LoadResultBounds.MaxFileBytes))}");
        }

        return read.Bytes.ToArray();
    }

    // Internal so the path-based read (taken off Linux) is tested on Linux too.
    internal static byte[] ReadByPath(string resultPath)
    {
        try
        {
            FileInfo info = new(resultPath);
            if (!info.Exists || info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.Directory) || info.Attributes.HasFlag(FileAttributes.Device) || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw LoadResultRefusedException.Sandbox($"the result file {ShownText.Neutralise(resultPath)} is missing or not a regular file");
            }

            if (info.Length > LoadResultBounds.MaxFileBytes)
            {
                throw LoadResultRefusedException.Sandbox($"the result file is past the {LoadResultBounds.MaxFileBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)}-byte bound");
            }

            byte[] bytes = File.ReadAllBytes(resultPath);
            return bytes.LongLength <= LoadResultBounds.MaxFileBytes
                ? bytes
                : throw LoadResultRefusedException.Sandbox("the result file grew past its bound while it was read");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw LoadResultRefusedException.Sandbox($"the result file {ShownText.Neutralise(resultPath)} could not be read: {ShownText.Neutralise(ex.Message)}");
        }
    }
}
