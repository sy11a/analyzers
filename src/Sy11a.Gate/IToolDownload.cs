namespace Sy11a.Gate;

// The seam the external-tool installers use to fetch a file: the shared
// streaming download of `ToolDownload` is the production implementation, a
// test supplies its own double instead of the network.
public interface IToolDownload
{
    Task DownloadToFileAsync(Uri uri, string destinationPath, TimeSpan timeout, CancellationToken cancellationToken);
}
