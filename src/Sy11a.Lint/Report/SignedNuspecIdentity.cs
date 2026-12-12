using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace Sy11a.Lint.Report;

// #1340: the id and version a signed nupkg names for itself. PackageSignatureTrust
// takes the id and version of a package from its folder path; a genuine signed nupkg
// filed under another id or version would pass the signature, author and dll checks,
// so the verified copy's own nuspec must name the same id and version. The nupkg
// must hold exactly one root-level *.nuspec entry (no '/' or '\' in its name), at
// most MaxNuspecBytes, parsed with DTDs prohibited and no resolver; package/metadata/id
// and package/metadata/version are read by local name (the nuspec namespace varies
// by schema version). Anything missing, ambiguous, oversized or unreadable does not
// match.
internal static class SignedNuspecIdentity
{
    // The largest nuspec entry read (1 MiB); a real nuspec is a few KiB, a bigger
    // entry does not match rather than being buffered.
    private const int MaxNuspecBytes = 1024 * 1024;

    // True when the nupkg's single root-level nuspec names `id` (OrdinalIgnoreCase)
    // and `version` (both sides normalized; a side that does not normalize never
    // matches).
    internal static bool Matches(string nupkgPath, string id, string version)
    {
        return TryReadIdentity(nupkgPath) is { } signed
            && string.Equals(signed.Id, id, StringComparison.OrdinalIgnoreCase)
            && NormalizeVersion(signed.Version) is { } signedVersion
            && NormalizeVersion(version) is { } pathVersion
            && string.Equals(signedVersion, pathVersion, StringComparison.Ordinal);
    }

    // A NuGet version in the form the comparison uses: build metadata ("+...")
    // dropped, each numeric release part parsed as an integer (leading zeros
    // stripped, as NuGet does), the release part padded to three parts, a fourth
    // part of 0 dropped, all lower-case (1.0 -> 1.0.0, 1.0.0.0 -> 1.0.0,
    // 1.01.0 -> 1.1.0, 1.2.3+sha -> 1.2.3, 1.2.3-Preview -> 1.2.3-preview). null
    // when a release part is not a non-negative integer (empty, a sign, a letter,
    // whitespace, an overflow), so the versions do not match (fail closed).
    internal static string? NormalizeVersion(string version)
    {
        string withoutMetadata = version.Split('+', 2)[0];
        int dash = withoutMetadata.IndexOf('-', StringComparison.Ordinal);
        string release = dash < 0 ? withoutMetadata : withoutMetadata[..dash];
        string preRelease = dash < 0 ? string.Empty : withoutMetadata[dash..];

        List<int> parts = [];
        foreach (string part in release.Split('.'))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
            {
                return null;
            }

            parts.Add(number);
        }

        while (parts.Count < 3)
        {
            parts.Add(0);
        }

        if (parts.Count is 4 && parts[3] is 0)
        {
            parts.RemoveAt(3);
        }

        string normalizedRelease = string.Join('.', parts.Select(p => p.ToString(CultureInfo.InvariantCulture)));
        return (normalizedRelease + preRelease).ToLowerInvariant();
    }

    // The (id, version) of the nupkg's single root-level nuspec, or null when there
    // is none, several, an oversized one, or it does not parse.
    private static (string Id, string Version)? TryReadIdentity(string nupkgPath)
    {
        try
        {
            using FileStream stream = File.OpenRead(nupkgPath);
            using ZipArchive archive = new(stream, ZipArchiveMode.Read);
            byte[]? nuspec = FindRootNuspec(archive) is { } entry ? ReadBoundedEntry(entry) : null;
            return nuspec is null ? null : ParseIdentity(nuspec);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    // The one *.nuspec entry at the archive root (no '/' or '\' in its name); null
    // when there is none or more than one.
    private static ZipArchiveEntry? FindRootNuspec(ZipArchive archive)
    {
        ZipArchiveEntry? found = null;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (!entry.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase)
                || entry.FullName.Contains('/', StringComparison.Ordinal)
                || entry.FullName.Contains('\\', StringComparison.Ordinal))
            {
                continue;
            }

            if (found is not null)
            {
                return null;
            }

            found = entry;
        }

        return found;
    }

    // The entry's bytes, or null when it is larger than MaxNuspecBytes (the declared
    // length and the bytes actually read are both capped).
    private static byte[]? ReadBoundedEntry(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxNuspecBytes)
        {
            return null;
        }

        using Stream entryStream = entry.Open();
        using MemoryStream memory = new();
        byte[] buffer = new byte[81920];
        int read;
        while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
        {
            memory.Write(buffer, 0, read);
            if (memory.Length > MaxNuspecBytes)
            {
                return null;
            }
        }

        return memory.ToArray();
    }

    // package/metadata/id and package/metadata/version by local name; null when the
    // XML does not parse (DTDs prohibited, no resolver), the root is not `package`,
    // or either value is missing.
    private static (string Id, string Version)? ParseIdentity(byte[] nuspec)
    {
        XmlReaderSettings settings = new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        };
        try
        {
            using MemoryStream memory = new(nuspec, writable: false);
            using XmlReader reader = XmlReader.Create(memory, settings);
            XElement? root = XDocument.Load(reader).Root;
            XElement? metadata = root is { Name.LocalName: "package" } ? Child(root, "metadata") : null;
            string? id = Child(metadata, "id")?.Value.Trim();
            string? version = Child(metadata, "version")?.Value.Trim();
            return string.IsNullOrEmpty(id) || string.IsNullOrEmpty(version) ? null : (id, version);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static XElement? Child(XElement? parent, string localName) =>
        parent?.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, localName, StringComparison.Ordinal));
}
