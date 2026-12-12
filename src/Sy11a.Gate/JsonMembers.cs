using System.Text.Json;

namespace Sy11a.Gate;

// The array shapes every JSON report of the gates writes (#1029): an
// array of objects, each written by the caller's own member writer,
// and an array of strings. The framing — the array's start and end,
// the loop, the object's start and end — lives here once, so the
// reports write only their members and no two of them carry the same
// writer shape twice (SYA1201).
public static class JsonMembers
{
    // One array of objects under `name`: every item is one object
    // whose members `writeMembers` writes on the writer it is handed,
    // in the caller's order — the members are the report's own, the
    // frame is the helper's. A null list is a member the report does
    // not carry: nothing is written, not even an empty array — the
    // shape of every optional section of the gates' reports.
    public static void WriteObjects<T>(
        Utf8JsonWriter writer,
        string name,
        IEnumerable<T>? items,
        Action<Utf8JsonWriter, T> writeMembers)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(writeMembers);
        if (items is null)
        {
            return;
        }

        writer.WriteStartArray(name);
        foreach (T item in items)
        {
            writer.WriteStartObject();
            writeMembers(writer, item);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    // One array of strings under `name`: the values in the caller's
    // order, each one string of the array. A null list writes nothing,
    // like `WriteObjects`: an absent member is not an empty one.
    public static void WriteStrings(Utf8JsonWriter writer, string name, IEnumerable<string>? values)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(name);
        if (values is null)
        {
            return;
        }

        writer.WriteStartArray(name);
        foreach (string value in values)
        {
            writer.WriteStringValue(value);
        }

        writer.WriteEndArray();
    }
}
