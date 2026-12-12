namespace Sy11a.Gate.Settings;

// A section declares the leaves one gate owns. The checks keep the
// declaration unambiguous before a repository file is read.
//
// The type is a class and not a record on purpose: the whole objects name
// leaves of the section, so the two belong together and a copy of the
// section could hold a whole object that names no leaf. The constructor
// asks every question at once and the properties are get-only.
public sealed class SettingsSection
{
    public SettingsSection(
        string name,
        IReadOnlyList<SettingDeclaration> keys,
        IReadOnlyList<string>? wholeObjects = null,
        IReadOnlyList<string>? optionalMembers = null)
    {
        Name = ValidateName(name);
        Keys = ValidateKeys(keys);
        WholeObjects = ValidateWholeObjects(wholeObjects, Keys);
        OptionalMembers = ValidateOptionalMembers(optionalMembers, WholeObjects, Keys);
        ByKey = MapByKey(Keys);
    }

    public string Name { get; }

    public IReadOnlyList<SettingDeclaration> Keys { get; }

    // The declarations by the key inside the section. The map is built once,
    // when the section is built, so the readers of the section do not each
    // build their own.
    internal IReadOnlyDictionary<string, SettingDeclaration> ByKey { get; }

    // The objects the file gives whole. A whole object is a dotted prefix
    // of one or more declared keys: when the file holds the object, it must
    // hold every leaf below it, because a half-given object would mean
    // something the gate cannot read.
    public IReadOnlyList<string> WholeObjects { get; }

    // The members of a whole object that may be absent. Absent means the key
    // is not in the file; an optional object written as {} is present, and each
    // required leaf below it is then an error. When present, a member is read
    // and checked like any other member.
    public IReadOnlyList<string> OptionalMembers { get; }

    private static string ValidateName(string name)
    {
        foreach (string knownSection in SettingsFile.KnownSections)
        {
            if (string.Equals(name, knownSection, StringComparison.Ordinal))
            {
                return name;
            }
        }

        throw new ArgumentException("The section name is not a known settings section.", nameof(name));
    }

    private static IReadOnlyList<SettingDeclaration> ValidateKeys(IReadOnlyList<SettingDeclaration> keys)
    {
        if (keys is null)
        {
            throw new ArgumentException("The settings keys must not be null.", nameof(keys));
        }

        List<SettingDeclaration> validated = [with(keys.Count)];
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (SettingDeclaration key in keys)
        {
            AddKey(key, seen, validated);
        }

        ValidateNoDottedPrefixes(validated);
        return validated;
    }

    private static void AddKey(
        SettingDeclaration key,
        HashSet<string> seen,
        List<SettingDeclaration> validated)
    {
        if (key is null || key.Key is null)
        {
            throw new ArgumentException("A settings key must not be null.", nameof(key));
        }

        if (HasEmptySegment(key.Key))
        {
            throw new ArgumentException("A settings key must not contain an empty segment.", nameof(key));
        }

        if (!seen.Add(key.Key))
        {
            throw new ArgumentException("The settings keys must be distinct.", nameof(key));
        }

        validated.Add(key);
    }

    private static bool HasEmptySegment(string key)
    {
        foreach (string segment in key.Split('.'))
        {
            if (segment.Length is 0)
            {
                return true;
            }
        }

        return false;
    }

    private static void ValidateNoDottedPrefixes(IReadOnlyList<SettingDeclaration> keys)
    {
        for (int left = 0; left < keys.Count; left++)
        {
            for (int right = left + 1; right < keys.Count; right++)
            {
                if (IsDottedPrefix(keys[left].Key, keys[right].Key)
                    || IsDottedPrefix(keys[right].Key, keys[left].Key))
                {
                    throw new ArgumentException(
                        "A settings key must not be the dotted prefix of another key.",
                        nameof(keys));
                }
            }
        }
    }

    // The entries of a list, with every null or empty entry rejected. The
    // result is a new list, or an empty list when there are no entries.
    private static IReadOnlyList<string> NonEmptyEntries(
        IReadOnlyList<string>? entries,
        string emptyMessage,
        string paramName)
    {
        if (entries is null)
        {
            return [];
        }

        List<string> validated = [with(entries.Count)];
        foreach (string entry in entries)
        {
            if (string.IsNullOrEmpty(entry))
            {
                throw new ArgumentException(emptyMessage, paramName);
            }

            validated.Add(entry);
        }

        return validated;
    }

    // The whole objects of the section. Every one of them must be the
    // dotted prefix of a declared key: a whole object that names no leaf
    // would ask the file for something the section does not declare.
    private static IReadOnlyList<string> ValidateWholeObjects(
        IReadOnlyList<string>? wholeObjects,
        IReadOnlyList<SettingDeclaration> keys)
    {
        IReadOnlyList<string> named = NonEmptyEntries(
            wholeObjects,
            "A whole object must not be empty.",
            nameof(wholeObjects));
        foreach (string whole in named)
        {
            if (!IsPrefixOfAny(whole, keys))
            {
                throw new ArgumentException(
                    "A whole object must be the dotted prefix of at least one declared key.",
                    nameof(wholeObjects));
            }
        }

        return named;
    }

    // The optional members of the section. Each one must be distinct, name
    // a declared key or prefix, and lie below one of the whole objects.
    private static IReadOnlyList<string> ValidateOptionalMembers(
        IReadOnlyList<string>? optionalMembers,
        IReadOnlyList<string> wholeObjects,
        IReadOnlyList<SettingDeclaration> keys)
    {
        IReadOnlyList<string> named = NonEmptyEntries(
            optionalMembers,
            "An optional member must not be empty.",
            nameof(optionalMembers));
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (string member in named)
        {
            if (!seen.Add(member))
            {
                throw new ArgumentException("The optional members must be distinct.", nameof(optionalMembers));
            }

            if (!IsDeclaredKey(member, keys) && !IsPrefixOfAny(member, keys))
            {
                throw new ArgumentException(
                    "An optional member must be a declared key or the dotted prefix of a declared key.",
                    nameof(optionalMembers));
            }

            if (!IsBelowAnyWhole(member, wholeObjects))
            {
                throw new ArgumentException(
                    "An optional member must be below a whole object.",
                    nameof(optionalMembers));
            }
        }

        return named;
    }

    private static bool IsDeclaredKey(string key, IReadOnlyList<SettingDeclaration> keys)
    {
        foreach (SettingDeclaration declaration in keys)
        {
            if (string.Equals(key, declaration.Key, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsBelowAnyWhole(string member, IReadOnlyList<string> wholeObjects)
    {
        foreach (string whole in wholeObjects)
        {
            if (IsDottedPrefix(whole, member))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPrefixOfAny(string prefix, IReadOnlyList<SettingDeclaration> keys)
    {
        foreach (SettingDeclaration key in keys)
        {
            if (IsDottedPrefix(prefix, key.Key))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDottedPrefix(string prefix, string key)
        => key.StartsWith(prefix + ".", StringComparison.Ordinal);

    // The declarations by their key: the keys of a section are distinct, so
    // every declaration is in the map under its own key.
    private static IReadOnlyDictionary<string, SettingDeclaration> MapByKey(
        IReadOnlyList<SettingDeclaration> keys)
    {
        Dictionary<string, SettingDeclaration> byKey = [with(StringComparer.Ordinal)];
        foreach (SettingDeclaration key in keys)
        {
            byKey[key.Key] = key;
        }

        return byKey;
    }
}
