using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Sy11a.Deps.Mirror;

// The sidecar of one mirrored file (case 0011 R-020): where the bytes came
// from, when, how many there are and their SHA-256. The store writes it
// beside the data file and reads it back before trusting the file, so a
// pair that no longer matches itself reads as unreadable, never as fresh
// data: R-022 fails closed.
internal sealed record MirrorSidecar(Uri Url, DateTimeOffset FetchedAt, long Size, string Sha256)
{
    // The sidecar bytes exactly as the store writes them: four members and
    // nothing else, so a reader never has to choose between formats.
    public byte[] ToJson()
    {
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer, new JsonWriterOptions { MaxDepth = MirrorSources.MaxJsonDepth }))
        {
            writer.WriteStartObject();

            // `AbsoluteUri` is the escaped round-trip form: `ToString()`
            // is the display form, and there are percent-encoded urls it
            // does not parse back from as an equal `Uri` — such a pair
            // would read unreadable forever (review 1.2-r2, item N8).
            writer.WriteString("url", Url.AbsoluteUri);

            // "O" is the round-trip form, and UTC is the only clock the
            // mirror keeps: the age of a source (R-022) must not depend on
            // the reader's time zone.
            writer.WriteString("fetchedAt", FetchedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            writer.WriteNumber("size", Size);
            writer.WriteString("sha256", Sha256);
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    // A sidecar read back. Null on anything malformed — not JSON, trailing
    // content after the object, not an object, a member the writer never
    // wrote or the same one twice, a member missing or of the wrong kind,
    // a url that is not an absolute URI, a fetchedAt that is not the
    // round-trip format we write, a negative size, a sha256 that is not
    // 64 lowercase hex characters: a hand-edited or truncated sidecar
    // never vouches for data.
    public static MirrorSidecar? Parse(ReadOnlySpan<byte> json)
    {
        try
        {
            Utf8JsonReader reader = new(json, new JsonReaderOptions { MaxDepth = MirrorSources.MaxJsonDepth });
            using JsonDocument document = JsonDocument.ParseValue(ref reader);
            if (reader.Read())
            {
                // a second value after the object: not a sidecar of ours
                return null;
            }

            return ReadRoot(document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The SHA-256 of a data file, lowercase hex — the one form the writer
    // records and the reader compares.
    public static string Sha256Of(Stream stream) => Convert.ToHexStringLower(SHA256.HashData(stream));

    // The members of the sidecar, or null when one does not read back.
    // The sidecar is the store's own file and ToJson above is its only
    // writer, so a root that is not exactly what that writer emits — an
    // extra member such as $type or $ref, a duplicate, anything at all it
    // did not write — reads as unreadable: fail closed, and no polymorphic
    // or $type deserialization ever runs.
    private static MirrorSidecar? ReadRoot(JsonElement root)
    {
        if (root.ValueKind is not JsonValueKind.Object || !HasExactlyTheWrittenMembers(root))
        {
            return null;
        }

        string? url = MemberString(root, "url");
        string? fetchedAt = MemberString(root, "fetchedAt");
        string? sha256 = MemberString(root, "sha256");
        long? size = MemberInt64(root, "size");
        if (url is null || fetchedAt is null || sha256 is null || size is null)
        {
            return null;
        }

        if (size < 0 || !IsLowercaseSha256(sha256))
        {
            return null;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? parsedUrl))
        {
            return null;
        }

        if (!DateTimeOffset.TryParseExact(
                fetchedAt,
                "O",
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out DateTimeOffset parsedAt))
        {
            return null;
        }

        return new MirrorSidecar(parsedUrl, parsedAt, size.Value, sha256);
    }

    // True when the root carries exactly the four members the writer
    // emits — each of them once, and no other.
    private static bool HasExactlyTheWrittenMembers(JsonElement root)
    {
        int url = 0;
        int fetchedAt = 0;
        int size = 0;
        int sha256 = 0;
        int members = 0;
        foreach (JsonProperty property in root.EnumerateObject())
        {
            members++;
            switch (property.Name)
            {
                case "url":
                    {
                        url++;
                        break;
                    }

                case "fetchedAt":
                    {
                        fetchedAt++;
                        break;
                    }

                case "size":
                    {
                        size++;
                        break;
                    }

                case "sha256":
                    {
                        sha256++;
                        break;
                    }
            }
        }

        return members is 4 && url is 1 && fetchedAt is 1 && size is 1 && sha256 is 1;
    }

    // True for exactly 64 lowercase hex characters — the one form the
    // writer records and the reader compares.
    private static bool IsLowercaseSha256(string sha256)
    {
        if (sha256.Length is not 64)
        {
            return false;
        }

        foreach (char digit in sha256)
        {
            if (digit is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        return true;
    }

    // One string member of the sidecar, or null when it is missing or not
    // a string.
    private static string? MemberString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out JsonElement member) || member.ValueKind is not JsonValueKind.String)
        {
            return null;
        }

        return member.GetString();
    }

    // One integer member of the sidecar, or null when it is missing, not a
    // number or not an integer.
    private static long? MemberInt64(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out JsonElement member)
            || member.ValueKind is not JsonValueKind.Number
            || !member.TryGetInt64(out long value))
        {
            return null;
        }

        return value;
    }
}
