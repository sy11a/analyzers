using System.Text.Json;

namespace Sy11a.Deps.Mirror;

// One document of the mirror (case 0011 R-020): the id the report names,
// the URL it is downloaded from, the file it lands in under the store's
// directory, and the name of the array the document must hold — a 200
// that is JSON but not one of our documents (a CDN error object, `{}`)
// is not a fetch, so it never replaces the previous copy (review 1.2-r1,
// items 2 and 6). A record: two sources are the same source exactly when
// they read and write the same pair of files.
internal sealed record MirrorSource(string Id, Uri Uri, string FileName, string RequiredArray)
{
    // Null when the root is this source's document — an object whose
    // required array is there and is not empty — and the reason when it
    // is not. An empty array holds no data, and a mirror judged complete
    // on it would hold nothing at all.
    public static string? ShapeFailure(MirrorSource source, JsonElement root)
    {
        bool shaped = root.ValueKind is JsonValueKind.Object
            && root.TryGetProperty(source.RequiredArray, out JsonElement required)
            && required.ValueKind is JsonValueKind.Array
            && required.GetArrayLength() is not 0;
        return shaped ? null : $"not a {source.Id} document: no {source.RequiredArray} entries";
    }
}
