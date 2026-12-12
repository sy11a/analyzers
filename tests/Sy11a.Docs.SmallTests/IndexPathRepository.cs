using System.Globalization;
using System.Text;
using Sy11a.Docs.Repository;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// A git repository in a temporary directory whose .git/index is written by hand (#827): git itself refuses to add a path that is
/// empty or rooted, or that holds a '.', '..' or empty segment, so every row of <see cref="Rows"/> becomes one version 2 index
/// entry over a blob of its own — the shape of a hand-made index, which git still lists — beside a file of the working tree at
/// every path where a file of that name can live.
/// </summary>
public sealed class IndexPathRepository : IAsyncLifetime
{
    // Every path of the rows and whether the gate may follow it onto the disk.
    internal static readonly (string Path, bool WorkingTree)[] Rows =
    [
        // A path that names no place: the empty path — an index name git prints as './', the shape the read sees — rooted at the
        // file system or at a drive of it, a backslash and a colon: the walk and the open would not see the same path.
        ("./", false),
        ("/abs.md", false),
        ("C:\\abs.md", false),
        ("a:b.md", false),
        // A '.' or '..' segment, at the head and inside, and an empty segment: git refuses them in any index it writes.
        (".", false),
        ("..", false),
        ("a/./b.md", false),
        ("a/../b.md", false),
        ("a//b.md", false),
        // A reserved device name of Win32 (#827): the name alone and with an extension, the trailing dots and spaces a Win32
        // name drops before it compares, and the console buffers in any case — a device is no file, on any system.
        ("docs/CON", false),
        ("nul.md", false),
        ("CON.", false),
        ("nul. .", false),
        ("CONIN$", false),
        ("conout$ ", false),
        // A legal name beside a device name: the extension of a console buffer, a name that begins as one and is longer, a
        // number past the last device — the boundary of the refusal.
        ("CONIN$.txt", true),
        ("console.md", true),
        ("docs/lpt10.md", true),
        // A plain path of the index.
        ("docs/guide.md", true),
    ];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "sy11a-docs-index-" + Guid.NewGuid().ToString("N"));
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "sy11a-docs-index-scratch-" + Guid.NewGuid().ToString("N"));

    // The snapshot of the repository the rows read through.
    internal RepositorySnapshot Snapshot { get; private set; } = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The text of the blob the index names for the path, and the text of the file of the working tree: the answer of a read
    // names the side it took.
    internal static string IndexPathText(string path) => "the index text of '" + path + "'";

    internal static string DiskText(string path) => "the disk text of '" + path + "'";

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_scratch);

        // The fixture runs the host's real git, which the ownership check of git (#1042) judges: inside the test sandbox a
        // root-owned path reads as the nobody user and the host's git would be refused, and the owner of a path is the one
        // thing a test cannot fake - so the read is answered as a root-owned, unwritable chain through the seam until the
        // fixture is disposed.
        OwnershipReadSeam.SetRootOwned();

        GitCli git = new(_root);
        _ = await git.RunAsync(["init", "-q", "-b", "main"], Token);

        // The blob of every row, written by one hash-object call: the answer holds one object id per file, in their order.
        List<string> sources = [];
        List<string> paths = [];
        foreach ((string path, _) in Rows)
        {
            string source = Path.Combine(_scratch, "blob-" + paths.Count.ToString(CultureInfo.InvariantCulture));
            await File.WriteAllTextAsync(source, IndexPathText(path), Token);
            sources.Add(source);
            paths.Add(path);
        }

        string objectIds = await git.RunAsync(["hash-object", "-w", "--no-filters", .. sources], Token);
        Dictionary<string, string> blobOfPath = [with(StringComparer.Ordinal)];
        string[] ids = objectIds.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < ids.Length; i++)
        {
            blobOfPath[paths[i]] = ids[i].Trim();
        }

        // The working tree holds a file of its own at every path that names a file under the root: the refused paths of the rows
        // name one as well — `a//b.md` names `a/b.md`, `a/../b.md` names `b.md` — so the refusal, and not the shape of the disk,
        // is what turns the read to the blob.
        foreach ((string path, _) in Rows)
        {
            string? workingTree = WorkingTreePath(path);
            if (workingTree is not null)
            {
                string? directory = Path.GetDirectoryName(workingTree);
                if (directory is not null)
                {
                    Directory.CreateDirectory(directory);
                }

                await File.WriteAllTextAsync(workingTree, DiskText(path), Token);
            }
        }

        await File.WriteAllBytesAsync(Path.Combine(_root, ".git", "index"), BuildIndex(blobOfPath), Token);

        Snapshot = await RepositorySnapshot.LoadAsync(_root, Token);
    }

    public ValueTask DisposeAsync()
    {
        OwnershipReadSeam.Reset();
        Delete(_root);
        Delete(_scratch);
        return ValueTask.CompletedTask;
    }

    // The full path of the file of the working tree the path names — its empty, '.' and '..' segments applied the way the system
    // applies them — or null when the path names no file under the root: an empty path, a path rooted outside it, and the '.'
    // and '..' alone.
    private string? WorkingTreePath(string path)
    {
        if (path.Length is 0 || Path.IsPathRooted(path))
        {
            return null;
        }

        string[] segments = [.. path.Split('/').Where(segment => segment.Length > 0 && segment is not "." and not "..")];
        return segments.Length is 0 ? null : Path.Combine([_root, .. segments]);
    }

    // The bytes of a version 2 .git/index that holds one regular-file entry per row over its blob, sorted by path the way git
    // orders the index. The stat fields are zeroed — git lists an entry whatever they say — and the trailer of the checksum is
    // left uncomputed, all zeros, which git accepts on read.
    private static byte[] BuildIndex(Dictionary<string, string> blobOfPath)
    {
        List<byte> index = [.. "DIRC"u8];
        AddBigEndian(index, 2);
        AddBigEndian(index, (uint)blobOfPath.Count);
        foreach ((string path, string objectId) in blobOfPath.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            byte[] name = Encoding.UTF8.GetBytes(path);
            int entryStart = index.Count;
            foreach (uint field in new uint[] { 0, 0, 0, 0, 0, 0, 0x81A4, 0, 0, (uint)Encoding.UTF8.GetByteCount(IndexPathText(path)) })
            {
                AddBigEndian(index, field);
            }

            index.AddRange(Convert.FromHexString(objectId));
            index.Add((byte)(name.Length >> 8));
            index.Add((byte)(name.Length & 0xFF));
            index.AddRange(name);
            int padding = (8 - ((index.Count - entryStart) % 8)) % 8;
            index.AddRange(new byte[padding is 0 ? 8 : padding]);
        }

        // The trailer is the checksum of the index; all zeros means "not computed", which git accepts on read.
        index.AddRange(new byte[20]);
        return [.. index];
    }

    private static void AddBigEndian(List<byte> bytes, uint value)
    {
        bytes.Add((byte)(value >> 24));
        bytes.Add((byte)((value >> 16) & 0xFF));
        bytes.Add((byte)((value >> 8) & 0xFF));
        bytes.Add((byte)(value & 0xFF));
    }

    // A temporary directory the delete of which fails is left to the machine that cleans its temp.
    private static void Delete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
