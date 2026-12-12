using System.Text.Json;

namespace Sy11a.Arch.Cli;

// The load request file (#1369 S2b): the parent writes it into its own new
// run directory before the child starts; the child reads it first, before
// MSBuild is registered and before any repository code runs, so nothing of
// the repository can have changed it. A request past the bound or not of
// the contract is a programming error of the parent, and the child stops
// without a result (SY-SANDBOX in the parent).
internal static class LoadRequestFile
{
    private const long MaxBytes = 4L * 1024 * 1024;

    public static void Write(LoadRequest request, string path)
    {
        using FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, request, LoadRequestJsonContext.Default.LoadRequest);
    }

    public static LoadRequest Read(string path)
    {
        FileInfo info = new(path);
        if (!info.Exists || info.LinkTarget is not null || info.Length > MaxBytes)
        {
            throw new InvalidOperationException($"the load request {path} is missing, a link or larger than {MaxBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)} bytes (#1369)");
        }

        LoadRequest request = JsonSerializer.Deserialize(File.ReadAllBytes(path), LoadRequestJsonContext.Default.LoadRequest)
            ?? throw new InvalidOperationException($"the load request {path} holds JSON null (#1369)");
        return request.Schema == LoadRequest.CurrentSchema && request.Targets.Count is not 0
            ? request
            : throw new InvalidOperationException($"the load request {path} is not a schema v1 request with at least one target (#1369)");
    }
}
