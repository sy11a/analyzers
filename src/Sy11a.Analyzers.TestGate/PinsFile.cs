using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Sy11a.Analyzers.TestGate;

// The pins of the solution for SYT0010 (#1119): the Directory.Packages.props
// the package's target wired in as an additional file. The analyzer projects
// stay on the compiler API and the core library (the architecture), so the
// file is read with a scan and not with an XML parser.
//
// What it reads: the PackageVersion and GlobalPackageReference items (Include
// plus a Version attribute or child) and the VersionOverride of a
// PackageReference (attribute or child); a `$(Name)` in a version is resolved
// against the PropertyGroup properties of the same file.
// What it does not read: imported props (Import, GetPathOfFileAbove chains),
// Condition attributes (every element counts, every property is taken as if
// its condition held, the last definition winning), item metadata, properties
// set outside the file (command line, environment, other props) and the
// Update and Remove forms of an item. A pin spelled that way is missing here,
// and the rule stays silent for it.
internal static class PinsFile
{
    private const int MaxExpansionRounds = 8;

    // The pins of the solution: the props file the package's target wired in.
    // Without that file the rule is silent; with several, the first one wins
    // (the target wires the nearest one above the project).
    internal static ImmutableArray<PinnedPackage> Read(ImmutableArray<AdditionalText> additionalFiles, string fileName, CancellationToken cancellationToken)
    {
        foreach (AdditionalText file in additionalFiles)
        {
            if (file.Path is not { Length: > 0 } path || !HasFileName(path, fileName))
            {
                continue;
            }

            SourceText text = file.GetText(cancellationToken) ?? SourceText.From(string.Empty);
            return Parse(text.ToString());
        }

        return [];
    }

    internal static ImmutableArray<PinnedPackage> Parse(string text)
    {
        string file = RemoveComments(text);
        Dictionary<string, string> properties = ReadProperties(file);
        ImmutableArray<PinnedPackage>.Builder pins = ImmutableArray.CreateBuilder<PinnedPackage>();
        ReadElements(file, "PackageVersion", "Version", properties, pins);
        ReadElements(file, "GlobalPackageReference", "Version", properties, pins);
        ReadElements(file, "PackageReference", "VersionOverride", properties, pins);
        return pins.ToImmutable();
    }

    private static void ReadElements(
        string file,
        string elementName,
        string versionName,
        Dictionary<string, string> properties,
        ImmutableArray<PinnedPackage>.Builder pins)
    {
        string open = "<" + elementName;
        int cursor = 0;
        while (cursor < file.Length)
        {
            int start = file.IndexOf(open, cursor, StringComparison.Ordinal);
            if (start < 0)
            {
                return;
            }

            int nameEnd = start + open.Length;
            if (nameEnd < file.Length && !IsNameEnd(file[nameEnd]))
            {
                // Another element whose name starts with the same letters.
                cursor = nameEnd;
                continue;
            }

            cursor = ReadElement(file, nameEnd, elementName, versionName, properties, pins);
            if (cursor < 0)
            {
                return;
            }
        }
    }

    // One element: the pin it holds, and the position after the element (-1
    // when the element is not closed).
    private static int ReadElement(
        string file,
        int nameEnd,
        string elementName,
        string versionName,
        Dictionary<string, string> properties,
        ImmutableArray<PinnedPackage>.Builder pins)
    {
        int tagEnd = FindTagEnd(file, nameEnd);
        if (tagEnd < 0)
        {
            return -1;
        }

        string? include = null;
        string? version = null;
        int at = nameEnd;
        while (TryReadAttribute(file, ref at, out string name, out string value))
        {
            if (string.Equals(name, "Include", StringComparison.OrdinalIgnoreCase))
            {
                include = value;
            }
            else if (string.Equals(name, versionName, StringComparison.OrdinalIgnoreCase))
            {
                version = value;
            }
        }

        int after = tagEnd + 1;
        if (tagEnd > nameEnd && file[tagEnd - 1] != '/')
        {
            int close = file.IndexOf("</" + elementName, tagEnd, StringComparison.Ordinal);
            if (close < 0)
            {
                return -1;
            }

            after = close + 2 + elementName.Length;
            version ??= ReadChildText(file, tagEnd, close, versionName);
        }

        AddPin(pins, include, version, properties);
        return after;
    }

    // The pin the element holds: its id and its version, a `$(Name)` of the
    // version resolved against the file's properties. A version that stays
    // unresolved is no pin.
    private static void AddPin(
        ImmutableArray<PinnedPackage>.Builder pins,
        string? include,
        string? version,
        Dictionary<string, string> properties)
    {
        if (include is null || version is null)
        {
            return;
        }

        string id = include.Trim();
        string pin = NormalizeVersion(Expand(version, properties));
        if (id.Length is 0 || pin.Length is 0 || pin.IndexOf("$(", StringComparison.Ordinal) >= 0)
        {
            return;
        }

        pins.Add(new PinnedPackage(id, pin));
    }

    // The properties of the file's PropertyGroup elements: a child element
    // with a text value. A property is taken whatever its Condition says; the
    // last definition wins, as it does in MSBuild.
    private static Dictionary<string, string> ReadProperties(string file)
    {
        Dictionary<string, string> properties = [with(StringComparer.OrdinalIgnoreCase)];
        int cursor = 0;
        while (cursor < file.Length)
        {
            int start = file.IndexOf("<PropertyGroup", cursor, StringComparison.Ordinal);
            if (start < 0)
            {
                break;
            }

            int nameEnd = start + "<PropertyGroup".Length;
            int tagEnd = nameEnd < file.Length && IsNameEnd(file[nameEnd]) ? FindTagEnd(file, nameEnd) : -1;
            if (tagEnd < 0)
            {
                cursor = nameEnd;
                continue;
            }

            int close = file[tagEnd - 1] == '/' ? tagEnd : file.IndexOf("</PropertyGroup>", tagEnd, StringComparison.Ordinal);
            if (close < 0)
            {
                break;
            }

            ReadGroup(file, tagEnd + 1, close, properties);
            cursor = close + 1;
        }

        return properties;
    }

    // The `<Name>value</Name>` children of one group.
    private static void ReadGroup(string file, int start, int end, Dictionary<string, string> properties)
    {
        int cursor = start;
        while (cursor < end)
        {
            int open = file.IndexOf('<', cursor);
            if (open < 0 || open >= end)
            {
                return;
            }

            int nameStart = open + 1;
            int nameEnd = nameStart;
            while (nameEnd < end && !IsNameEnd(file[nameEnd]))
            {
                nameEnd++;
            }

            int tagEnd = nameEnd > nameStart && file[nameStart] != '/' ? FindTagEnd(file, nameEnd) : -1;
            if (tagEnd < 0 || tagEnd >= end)
            {
                cursor = open + 1;
                continue;
            }

            string name = file.Substring(nameStart, nameEnd - nameStart);
            int close = file[tagEnd - 1] == '/' ? -1 : file.IndexOf("</" + name + ">", tagEnd, StringComparison.Ordinal);
            if (close < 0 || close > end)
            {
                cursor = tagEnd + 1;
                continue;
            }

            string value = file.Substring(tagEnd + 1, close - tagEnd - 1).Trim();
            if (value.IndexOf('<') < 0)
            {
                properties[name] = value;
            }

            cursor = close + 1;
        }
    }

    // The text with every known `$(Name)` replaced; a property may name
    // another one, so the replacement runs a bounded number of rounds.
    private static string Expand(string text, Dictionary<string, string> properties)
    {
        string current = text;
        for (int round = 0; round < MaxExpansionRounds && current.IndexOf("$(", StringComparison.Ordinal) >= 0; round++)
        {
            string next = ExpandOnce(current, properties);
            if (string.Equals(next, current, StringComparison.Ordinal))
            {
                break;
            }

            current = next;
        }

        return current;
    }

    private static string ExpandOnce(string text, Dictionary<string, string> properties)
    {
        StringBuilder result = new(text.Length);
        int cursor = 0;
        while (cursor < text.Length)
        {
            int open = text.IndexOf("$(", cursor, StringComparison.Ordinal);
            int close = open < 0 ? -1 : text.IndexOf(')', open + 2);
            if (close < 0)
            {
                _ = result.Append(text, cursor, text.Length - cursor);
                break;
            }

            _ = result.Append(text, cursor, open - cursor);
            string name = text.Substring(open + 2, close - open - 2).Trim();
            _ = properties.TryGetValue(name, out string? value)
                ? result.Append(value)
                : result.Append(text, open, close - open + 1);
            cursor = close + 1;
        }

        return result.ToString();
    }

    // The end of a start tag: the '>' that closes it, or -1. A '>' inside an
    // attribute value does not close the tag.
    private static int FindTagEnd(string file, int start)
    {
        char quote = '\0';
        for (int at = start; at < file.Length; at++)
        {
            char character = file[at];
            if (quote is not '\0')
            {
                if (character == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (character is '"' or '\'')
            {
                quote = character;
                continue;
            }

            if (character == '>')
            {
                return at;
            }
        }

        return -1;
    }

    // The next attribute of a start tag: its name and its value, with the
    // position moved past it.
    private static bool TryReadAttribute(string file, ref int at, out string name, out string value)
    {
        name = string.Empty;
        value = string.Empty;

        int nameStart = SkipWhitespace(file, at);
        int nameEnd = AttributeNameEnd(file, nameStart);
        if (nameEnd == nameStart)
        {
            return false;
        }

        name = file.Substring(nameStart, nameEnd - nameStart);
        at = nameEnd;

        int equals = SkipWhitespace(file, at);
        if (equals >= file.Length || file[equals] != '=')
        {
            return false;
        }

        int quoteAt = SkipWhitespace(file, equals + 1);
        if (quoteAt >= file.Length || (file[quoteAt] != '"' && file[quoteAt] != '\''))
        {
            return false;
        }

        char quote = file[quoteAt];
        int valueStart = quoteAt + 1;
        int valueEnd = ValueEnd(file, valueStart, quote);
        if (valueEnd < 0)
        {
            return false;
        }

        value = file.Substring(valueStart, valueEnd - valueStart);
        at = valueEnd + 1;
        return true;
    }

    // The end of the attribute name: the '=' that starts its value, or the
    // end of the tag when the tag holds no attribute left.
    private static int AttributeNameEnd(string file, int start)
    {
        int at = start;
        while (at < file.Length
            && file[at] != '='
            && !char.IsWhiteSpace(file[at])
            && file[at] != '>'
            && file[at] != '/')
        {
            at++;
        }

        return at;
    }

    // The end of the quoted value, or -1 when the quote is not closed.
    private static int ValueEnd(string file, int start, char quote)
    {
        int at = start;
        while (at < file.Length && file[at] != quote)
        {
            at++;
        }

        return at < file.Length ? at : -1;
    }

    // The first position at or after `at` that is not whitespace.
    private static int SkipWhitespace(string file, int at)
    {
        while (at < file.Length && char.IsWhiteSpace(file[at]))
        {
            at++;
        }

        return at;
    }

    // The text of the child element with the given name, between its start
    // and end tags, inside the element that spans start to end.
    private static string? ReadChildText(string file, int start, int end, string childName)
    {
        string open = "<" + childName;
        int at = file.IndexOf(open, start, StringComparison.Ordinal);
        while (at >= 0 && at < end && at + open.Length < file.Length && !IsNameEnd(file[at + open.Length]))
        {
            at = file.IndexOf(open, at + 1, StringComparison.Ordinal);
        }

        if (at < 0 || at > end)
        {
            return null;
        }

        int openEnd = FindTagEnd(file, at + open.Length);
        if (openEnd < 0 || openEnd > end || file[openEnd - 1] == '/')
        {
            return null;
        }

        int close = file.IndexOf("</" + childName + ">", openEnd, StringComparison.Ordinal);
        if (close < 0 || close > end)
        {
            return null;
        }

        return file.Substring(openEnd + 1, close - openEnd - 1).Trim();
    }

    // The file without its comments: an XML comment can hold a PackageVersion
    // element that is not one.
    private static string RemoveComments(string text)
    {
        int first = text.IndexOf("<!--", StringComparison.Ordinal);
        if (first < 0)
        {
            return text;
        }

        StringBuilder file = new(text.Length);
        int cursor = 0;
        while (true)
        {
            int start = text.IndexOf("<!--", cursor, StringComparison.Ordinal);
            if (start < 0)
            {
                _ = file.Append(text, cursor, text.Length - cursor);
                break;
            }

            _ = file.Append(text, cursor, start - cursor);
            int end = text.IndexOf("-->", start + 4, StringComparison.Ordinal);
            if (end < 0)
            {
                break;
            }

            cursor = end + 3;
        }

        return file.ToString();
    }

    // The name of an element ends at a space, a slash or the end of the tag.
    private static bool IsNameEnd(char character) => character is ' ' or '\t' or '\r' or '\n' or '/' or '>';

    // The version a pin spells: the exact version of a range pin ("[1.2.3]") is
    // the version the range holds. A range with two bounds keeps its text: it
    // pins no single version.
    private static string NormalizeVersion(string version)
    {
        string text = version.Trim();
        if (text.Length > 1
            && (text[0] is '[' or '(')
            && (text[text.Length - 1] is ']' or ')')
            && text.IndexOf(',') < 0)
        {
            return text.Substring(1, text.Length - 2).Trim();
        }

        return text;
    }

    private static bool HasFileName(string path, string fileName)
    {
        int index = path.LastIndexOfAny(['/', '\\']);
        string name = index < 0 ? path : path.Substring(index + 1);
        return string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase);
    }
}
