using System.Globalization;
using System.Text.Json;

namespace Sy11a.Gate.Settings;

// The reader of one section of the settings file. The section declares its
// leaves; this reader walks the file's object against that declaration and
// refuses everything the declaration does not name. Decision 0010 reads
// strictly: a typo must never loosen a setting silently, so an unknown key
// is a problem and not a value the gate ignores.
internal sealed class SettingsSectionReader
{
    private readonly SettingsSection _section;
    private readonly ISettingsRepository _repository;
    private readonly List<SettingsError> _errors = [];
    private readonly Dictionary<string, SettingValue> _values = [with(StringComparer.Ordinal)];
    private readonly IReadOnlyDictionary<string, SettingDeclaration> _declarations;
    private readonly HashSet<string> _given = [with(StringComparer.Ordinal)];
    private readonly HashSet<string> _wholeObjectsPresent = [with(StringComparer.Ordinal)];
    private readonly HashSet<string> _optionalObjectsPresent = [with(StringComparer.Ordinal)];

    public SettingsSectionReader(SettingsSection section, ISettingsRepository repository)
    {
        _section = section;
        _repository = repository;
        _declarations = section.ByKey;
    }

    public IReadOnlyList<SettingsError> Errors => _errors;

    // The values the file gave, by the key inside the section. A key the
    // file does not mention keeps the default of its declaration.
    public IReadOnlyDictionary<string, SettingValue> Values => _values;

    public void Read(JsonElement element)
    {
        Walk(element, prefix: string.Empty);
        CheckWholeObjects();
    }

    // One object of the section: every key of it is read against the
    // declaration, in the order the file holds them.
    private void Walk(JsonElement element, string prefix)
    {
        // A key the object holds twice is one problem at the key's path; only
        // its first occurrence is read, so the second does not add noise.
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                string key = prefix.Length is 0 ? property.Name : prefix + "." + property.Name;
                _errors.Add(new SettingsError(KeyPath(key), SettingsProblems.RepeatedKey(property.Name)));
                continue;
            }

            ReadProperty(prefix, property);
        }
    }

    private void ReadProperty(string prefix, JsonProperty property)
    {
        // A name with a '.' in it is a shortcut the declaration does not
        // take: the file writes the leaves of a group as nested objects.
        // A dotted name is refused, so a file cannot spell a key the reader
        // would read under another name.
        if (property.Name.Contains('.', StringComparison.Ordinal))
        {
            string dotted = prefix.Length is 0 ? property.Name : prefix + "." + property.Name;
            _errors.Add(new SettingsError(
                KeyPath(dotted),
                "The key '" + property.Name + "' must be written as nested objects, not as a dotted name"));
            return;
        }

        string key = prefix.Length is 0 ? property.Name : prefix + "." + property.Name;
        if (_declarations.TryGetValue(key, out SettingDeclaration? declaration))
        {
            _given.Add(key);
            ReadLeaf(declaration, property.Value);
            return;
        }

        // A key the declaration does not name is unknown, unless it is the
        // dotted prefix of a key it does name ("fileLimits" for the leaves
        // below it). Such a prefix must be an object the reader walks into.
        if (!IsPrefix(key))
        {
            _errors.Add(new SettingsError(KeyPath(key), "The key '" + key + "' is unknown."));
            return;
        }

        if (property.Value.ValueKind is not JsonValueKind.Object)
        {
            _errors.Add(new SettingsError(KeyPath(key), "The key '" + key + "' must be an object."));
            return;
        }

        // The object is in the file, so it must be given whole: every leaf
        // below it has to be there too.
        if (_section.WholeObjects.Contains(key, StringComparer.Ordinal))
        {
            _wholeObjectsPresent.Add(key);
        }

        // An optional member written as an object, empty or not, is present.
        if (_section.OptionalMembers.Contains(key, StringComparer.Ordinal))
        {
            _optionalObjectsPresent.Add(key);
        }

        Walk(property.Value, key);
    }

    // The value of a declared leaf, read by the kind of its declaration.
    private void ReadLeaf(SettingDeclaration declaration, JsonElement value)
    {
        switch (declaration)
        {
            case IntSetting intSetting:
                {
                    ReadInt(intSetting, value);
                    break;
                }

            case BoolSetting boolSetting:
                {
                    ReadBool(boolSetting, value);
                    break;
                }

            case ChoiceSetting choiceSetting:
                {
                    ReadChoice(choiceSetting, value);
                    break;
                }

            case PathSetting pathSetting:
                {
                    ReadPath(pathSetting, value);
                    break;
                }

            case StringListSetting:
            case PathPairListSetting:
                {
                    ReadListLeaf(declaration, value);
                    break;
                }

            case AllowPathsSetting allowSetting:
                {
                    ReadAllowPaths(allowSetting, value);
                    break;
                }

            default:
                {
                    _errors.Add(new SettingsError(KeyPath(declaration.Key), "The key '" + declaration.Key + "' has an unknown kind."));
                    break;
                }
        }
    }

    // The leaf of a list: the file holds an array for it, and the kind of
    // the list tells the reader how to read one entry of it. Only the two
    // list kinds reach this method.
    private void ReadListLeaf(SettingDeclaration setting, JsonElement value)
    {
        if (setting is StringListSetting listSetting)
        {
            ReadStringList(listSetting, value);
        }
        else if (setting is PathPairListSetting pairSetting)
        {
            ReadPathPairs(pairSetting, value);
        }
    }

    // An int: a whole number inside the range of the declaration. The
    // ceiling of the package is the top of the range, so the message names
    // it: a repository may move a value inside the ceiling, never past it.
    private void ReadInt(IntSetting setting, JsonElement value)
    {
        if (value.ValueKind is not JsonValueKind.Number || !value.TryGetInt32(out int number))
        {
            // A whole number too large for int32 is above the ceiling, and
            // the message says so; any other non-int32 number is out of range.
            bool beyondInt32 = value.ValueKind is JsonValueKind.Number && IsDigitsOnly(value.GetRawText());
            _errors.Add(new SettingsError(KeyPath(setting.Key), beyondInt32 ? AboveCeilingMessage(setting) : IntMessage(setting)));
            return;
        }

        if (number > setting.Max)
        {
            _errors.Add(new SettingsError(KeyPath(setting.Key), AboveCeilingMessage(setting)));
            return;
        }

        if (number < setting.Min)
        {
            _errors.Add(new SettingsError(KeyPath(setting.Key), IntMessage(setting)));
            return;
        }

        _values[setting.Key] = new SettingValue.Number(number);
    }

    // True for a plain positive whole number written with digits only.
    private static bool IsDigitsOnly(string raw)
    {
        foreach (char c in raw)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return raw.Length > 0;
    }

    private void ReadBool(BoolSetting setting, JsonElement value)
    {
        if (value.ValueKind is JsonValueKind.True)
        {
            _values[setting.Key] = new SettingValue.Flag(Value: true);
            return;
        }

        if (value.ValueKind is JsonValueKind.False)
        {
            _values[setting.Key] = new SettingValue.Flag(Value: false);
            return;
        }

        _errors.Add(new SettingsError(KeyPath(setting.Key), "The key '" + setting.Key + "' must be true or false."));
    }

    // A choice: one of the values the declaration allows, compared
    // ordinally, because the spelling is what the gate reads.
    private void ReadChoice(ChoiceSetting setting, JsonElement value)
    {
        if (value.ValueKind is JsonValueKind.String)
        {
            string text = value.GetString()!;
            if (setting.Values.Contains(text, StringComparer.Ordinal))
            {
                _values[setting.Key] = new SettingValue.Choice(text);
                return;
            }
        }

        _errors.Add(new SettingsError(KeyPath(setting.Key), ChoiceMessage(setting)));
    }

    // A path: a path inside the repository. When the declaration says the
    // path must exist, the file names a file or a directory of the
    // repository, not a path the gate would create later.
    private void ReadPath(PathSetting setting, JsonElement value)
    {
        string prefix = "The key '" + setting.Key + "' must be a repository-relative path: ";
        string? text = ReadText(value, setting.Key, "The key '" + setting.Key + "' must be a repository-relative path.");
        if (text is null)
        {
            return;
        }

        // An empty path of a key the file may leave out is a mistake the
        // hint names: the default of the key applies when the key is
        // absent, and an empty path is not that.
        if (text.Length is 0 && MayBeOmitted(setting.Key))
        {
            _errors.Add(new SettingsError(
                KeyPath(setting.Key),
                prefix + SettingsPathRules.Problem(text) + "; omit the key (the default applies)."));
            return;
        }

        if (!TryRepositoryPath(setting.Key, text, prefix))
        {
            return;
        }

        if (setting.MustExist)
        {
            bool? exists = TryExists(setting.Key, text);
            if (exists is null)
            {
                return;
            }

            if (!exists.Value)
            {
                _errors.Add(new SettingsError(KeyPath(setting.Key), "The key '" + setting.Key + "' must name an existing file or directory of the repository."));
                return;
            }
        }

        _values[setting.Key] = new SettingValue.FilePath(text);
    }

    // A list of strings: globs, or paths the repository adds to a list of
    // the package. An entry of a path list must be a repository path; the
    // list only grows, so the file may add entries but never remove one.
    private void ReadStringList(StringListSetting setting, JsonElement value)
    {
        ReadArray(
            setting,
            value,
            "an array of strings",
            (item, index) => ReadEntry(setting, item, index),
            entries => new SettingValue.TextList(entries));
    }

    // A list of path pairs: two paths each, and both of them must exist,
    // because the gate compares the file with the file it stands for.
    private void ReadPathPairs(PathPairListSetting setting, JsonElement value)
    {
        ReadArray(
            setting,
            value,
            "an array of path pairs",
            (item, index) => ReadPair(setting, item, index),
            entries => new SettingValue.PairList(entries));
    }

    // The array of a list setting: the value must be an array, and every
    // entry is read by the reader of the kind of the list. The first entry
    // that fails ends the walk, and the list is not read at all.
    private void ReadArray<TEntry>(
        SettingDeclaration setting,
        JsonElement value,
        string expected,
        Func<JsonElement, int, TEntry?> readEntry,
        Func<IReadOnlyList<TEntry>, SettingValue> toValue)
        where TEntry : class
    {
        if (value.ValueKind is not JsonValueKind.Array)
        {
            _errors.Add(new SettingsError(KeyPath(setting.Key), "The key '" + setting.Key + "' must be " + expected + "."));
            return;
        }

        List<TEntry> entries = [];
        int index = 0;
        foreach (JsonElement item in value.EnumerateArray())
        {
            TEntry? entry = readEntry(item, index);
            if (entry is null)
            {
                return;
            }

            entries.Add(entry);
            index++;
        }

        _values[setting.Key] = toValue(entries);
    }

    // A list of allowPaths entries (case 0013 R-030): the file holds an
    // array, and every entry of it is one allow entry - a path glob, the
    // rule ids it exempts and a reason. The shape is read here; which rule
    // ids an entry may name is the owning gate's own word, on the loaded
    // values.
    private void ReadAllowPaths(AllowPathsSetting setting, JsonElement value)
    {
        ReadArray(
            setting,
            value,
            "an array of allow entries",
            (item, index) => ReadAllowEntry(setting, item, index),
            entries => new SettingValue.AllowPaths(entries));
    }

    // One entry of the list: an object of exactly 'path', 'rules' and
    // 'reason'. A key the entry does not name is unknown, a member the
    // entry lacks is missing, and each member is read by its own kind:
    // the glob must parse (a repository-relative path with the wildcards
    // of the house matcher, the same rules every settings path holds),
    // the rules are strings and the reason is text that is not empty.
    private SettingAllowPath? ReadAllowEntry(AllowPathsSetting setting, JsonElement item, int index)
    {
        string entry = Entry(setting.Key, index);
        if (item.ValueKind is not JsonValueKind.Object)
        {
            _errors.Add(new SettingsError(KeyPath(setting.Key), "The entry '" + entry + "' must be an object of 'path', 'rules' and 'reason'."));
            return null;
        }

        if (!TryReadAllowMembers(setting, entry, item, out string? path, out IReadOnlyList<string>? rules, out string? reason))
        {
            return null;
        }

        if (path is null || rules is null || reason is null)
        {
            _errors.Add(new SettingsError(KeyPath(setting.Key), "The entry '" + entry + "' must give 'path', 'rules' and 'reason'."));
            return null;
        }

        return new SettingAllowPath(path, rules, reason);
    }

    // The members of one entry, read each by its own kind. False when a
    // member failed or an unknown key stopped the walk - its error is
    // already named - and true with a null member the entry did not give.
    private bool TryReadAllowMembers(
        AllowPathsSetting setting,
        string entry,
        JsonElement item,
        out string? path,
        out IReadOnlyList<string>? rules,
        out string? reason)
    {
        path = null;
        rules = null;
        reason = null;
        int errorsBefore = _errors.Count;
        foreach (JsonProperty property in item.EnumerateObject())
        {
            switch (property.Name)
            {
                case "path":
                    {
                        path = ReadAllowPathMember(setting, entry, property.Value);
                        break;
                    }

                case "rules":
                    {
                        rules = ReadAllowRules(setting, entry, property.Value);
                        break;
                    }

                case "reason":
                    {
                        reason = ReadAllowReason(setting, entry, property.Value);
                        break;
                    }

                default:
                    {
                        _errors.Add(new SettingsError(
                            KeyPath(setting.Key),
                            "The key '" + property.Name + "' of the entry '" + entry + "' is unknown; an entry holds 'path', 'rules' and 'reason'."));
                        return false;
                    }
            }

            // A member whose read failed has named its own error already: the walk
            // stops at the first one, as the readers of the other lists do.
            if (_errors.Count > errorsBefore)
            {
                return false;
            }
        }

        return true;
    }

    // The 'path' member: a non-empty string that parses as a glob the house
    // matcher reads - a repository-relative '/'-separated path, the same
    // rules every settings path holds, with the wildcards the matcher takes.
    // A glob that does not parse is refused here (R-031: exit 2).
    private string? ReadAllowPathMember(AllowPathsSetting setting, string entry, JsonElement value)
    {
        if (ReadText(value, setting.Key, "The 'path' of the entry '" + entry + "' must be a string.") is not { } text)
        {
            return null;
        }

        if (text is { Length: 0 })
        {
            _errors.Add(new SettingsError(KeyPath(setting.Key), "The 'path' of the entry '" + entry + "' must not be empty."));
            return null;
        }

        string? problem = SettingsPathRules.Problem(text);
        if (problem is not null)
        {
            _errors.Add(new SettingsError(
                KeyPath(setting.Key),
                "The 'path' of the entry '" + entry + "' does not parse as a glob: " + problem + "."));
            return null;
        }

        return text;
    }

    // The 'rules' member: an array of rule ids, each a non-empty string.
    // Whether an id is a rule the entry may name is the gate's own word;
    // the reader refuses only a member that is no array of strings.
    private IReadOnlyList<string>? ReadAllowRules(AllowPathsSetting setting, string entry, JsonElement value)
    {
        if (value.ValueKind is not JsonValueKind.Array)
        {
            _errors.Add(new SettingsError(KeyPath(setting.Key), "The 'rules' of the entry '" + entry + "' must be an array of rule ids."));
            return null;
        }

        List<string> rules = [];
        foreach (JsonElement rule in value.EnumerateArray())
        {
            if (rule.ValueKind is not JsonValueKind.String || rule.GetString() is not { Length: > 0 } id)
            {
                _errors.Add(new SettingsError(KeyPath(setting.Key), "The 'rules' of the entry '" + entry + "' must hold non-empty strings."));
                return null;
            }

            rules.Add(id);
        }

        return rules;
    }

    // The 'reason' member: text a reviewer reads, and never empty or
    // whitespace (R-031: an entry without a reason is a mistake, not a
    // choice).
    private string? ReadAllowReason(AllowPathsSetting setting, string entry, JsonElement value)
    {
        string? text = ReadText(value, setting.Key, "The 'reason' of the entry '" + entry + "' must be a string.");
        if (text is null)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            _errors.Add(new SettingsError(KeyPath(setting.Key), "The 'reason' of the entry '" + entry + "' must not be empty."));
            return null;
        }

        return text;
    }

    // One entry of a list of strings: a non-empty string, and a repository
    // path when the declaration says the entries are paths.
    private string? ReadEntry(StringListSetting setting, JsonElement item, int index)
    {
        string entry = Entry(setting.Key, index);
        string? text = ReadText(item, setting.Key, "The entry '" + entry + "' must be a string.");
        if (text is null)
        {
            return null;
        }

        if (text.Length is 0)
        {
            _errors.Add(new SettingsError(KeyPath(setting.Key), "The entry '" + entry + "' must not be empty."));
            return null;
        }

        if (setting.EntriesArePaths
            && !TryRepositoryPath(setting.Key, text, "The entry '" + entry + "' must be a repository-relative path: "))
        {
            return null;
        }

        return text;
    }

    // One pair of the list of path pairs: two paths, both of them named by
    // the file.
    private SettingPathPair? ReadPair(PathPairListSetting setting, JsonElement item, int index)
    {
        string entry = Entry(setting.Key, index);
        if (item.ValueKind is not JsonValueKind.Array || item.GetArrayLength() is not 2)
        {
            _errors.Add(new SettingsError(KeyPath(setting.Key), "The entry '" + entry + "' must be an array of two paths."));
            return null;
        }

        string? first = ReadPairPath(setting, entry, item[0]);
        string? second = ReadPairPath(setting, entry, item[1]);
        if (first is null || second is null)
        {
            return null;
        }

        return new SettingPathPair(first, second);
    }

    // One path of a pair: a repository path that exists.
    private string? ReadPairPath(PathPairListSetting setting, string entry, JsonElement value)
    {
        string? text = ReadText(value, setting.Key, "The entry '" + entry + "' must hold two paths.");
        if (text is null)
        {
            return null;
        }

        if (!TryRepositoryPath(setting.Key, text, "The path '" + text + "' of the entry '" + entry + "' must be a repository-relative path: "))
        {
            return null;
        }

        bool? exists = TryExists(setting.Key, text);
        if (exists is null)
        {
            return null;
        }

        if (!exists.Value)
        {
            _errors.Add(new SettingsError(KeyPath(setting.Key), "The path '" + text + "' of the entry '" + entry + "' does not exist in the repository."));
            return null;
        }

        return text;
    }

    // The text of a value: the value must hold a string. The message names
    // the place the string was expected, so the report says which key or
    // which entry is wrong.
    private string? ReadText(JsonElement value, string key, string message)
    {
        if (value.ValueKind is not JsonValueKind.String)
        {
            _errors.Add(new SettingsError(KeyPath(key), message));
            return null;
        }

        return value.GetString();
    }

    // The path of a setting: it must be a repository-relative path, because
    // the gate reads it on every machine and never a path of the machine.
    // The three readers of a path ask the same question, so they ask it
    // here, and the message of the caller names the path it refuses.
    private bool TryRepositoryPath(string key, string text, string message)
    {
        string? problem = SettingsPathRules.Problem(text);
        if (problem is null)
        {
            return true;
        }

        _errors.Add(new SettingsError(KeyPath(key), message + problem + "."));
        return false;
    }

    // The path in the repository: the view knows which paths the repository
    // holds. The path of a setting holds no '.' or '..' segment, so the
    // path stays under the root.
    // A view that cannot answer for a path is a problem of the setting that
    // names the path, at the setting's key path, not of the whole file.
    private bool? TryExists(string key, string relativePath)
    {
        try
        {
            return _repository.Exists(relativePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _errors.Add(new SettingsError(
                KeyPath(key),
                "The path '" + relativePath + "' of the key '" + key + "' could not be checked in the repository."));
            return null;
        }
    }

    // A whole object must be given whole: when the file holds one of them,
    // it must hold every leaf below it. A leaf the file does not mention is
    // a problem of the object, and the problem sits at the object, because
    // the object is what the repository meant to give. An optional member
    // of the object may be absent (its key not in the file); one written as
    // an empty object is present, and its missing leaves are errors at their
    // own key paths.
    private void CheckWholeObjects()
    {
        foreach (string whole in _section.WholeObjects)
        {
            if (!_wholeObjectsPresent.Contains(whole))
            {
                continue;
            }

            foreach (SettingDeclaration declaration in _section.Keys)
            {
                if (!IsBelow(declaration.Key, whole)
                    || _given.Contains(declaration.Key)
                    || IsOptional(declaration.Key))
                {
                    continue;
                }

                string? emptyMember = PresentOptionalWithoutLeaves(declaration.Key);
                if (emptyMember is not null)
                {
                    // The optional object is in the file but gives no leaf (an
                    // empty object): each leaf it lacks is an error at its own key.
                    _errors.Add(new SettingsError(
                        KeyPath(declaration.Key),
                        "The object '" + Member(whole, emptyMember) + "' must give '" + Member(emptyMember, declaration.Key) + "' when it is present"));
                    continue;
                }

                _errors.Add(new SettingsError(
                    KeyPath(whole),
                    "The object '" + whole + "' must give '" + Member(whole, declaration.Key) + "' when it is present"));
            }
        }
    }

    // The name of the member inside the object: the key below the object
    // without the name of the object itself.
    private static string Member(string whole, string key) => key[(whole.Length + 1)..];

    // The key is below the object: the object is the dotted prefix of it.
    private static bool IsBelow(string key, string whole)
        => key.StartsWith(whole + ".", StringComparison.Ordinal);

    // The key is the member itself or lies below it.
    private static bool IsAtOrBelow(string key, string member)
        => string.Equals(key, member, StringComparison.Ordinal) || IsBelow(key, member);

    // An optional member is absent (its key is not in the file) or present.
    // Present means the file gives the member as an object, empty ("o": {})
    // or not, or gives a leaf at or below it; a present member is read and
    // checked like any other member, so each leaf it lacks is an error. The key
    // is optional only while its member is absent.
    private bool IsOptional(string key)
    {
        foreach (string member in _section.OptionalMembers)
        {
            if (!IsAtOrBelow(key, member))
            {
                continue;
            }

            bool given = _optionalObjectsPresent.Contains(member);
            foreach (SettingDeclaration declaration in _section.Keys)
            {
                if (IsAtOrBelow(declaration.Key, member)
                    && _given.Contains(declaration.Key))
                {
                    given = true;
                    break;
                }
            }

            if (!given)
            {
                return true;
            }
        }

        return false;
    }

    // The optional object member the file gives as an object but with no leaf
    // at or below it, and under which the key lies; null when there is none.
    private string? PresentOptionalWithoutLeaves(string key)
    {
        foreach (string member in _section.OptionalMembers)
        {
            if (!_optionalObjectsPresent.Contains(member) || !IsBelow(key, member))
            {
                continue;
            }

            bool anyGiven = false;
            foreach (SettingDeclaration declaration in _section.Keys)
            {
                if (IsBelow(declaration.Key, member) && _given.Contains(declaration.Key))
                {
                    anyGiven = true;
                    break;
                }
            }

            if (!anyGiven)
            {
                return member;
            }
        }

        return null;
    }

    // The key may be left out of the file: the default of the key then
    // applies. A key a whole object holds must be given when the object is
    // given, so leaving it out is no choice, and the hint of an empty path
    // would be a lie.
    //
    // A key that equals an optional member may be left out. A key below an
    // optional member may be left out only when it is the only declared key
    // at or below that member: with a sibling below the same member, the
    // member is given whole or not at all, and the key alone may not be
    // left out.
    //
    // The declarations say this, and not what the file gives: unlike
    // IsOptional, this looks at the declarations only, because the file
    // may hold the key and the key is required all the same.
    private bool MayBeOmitted(string key)
    {
        foreach (string member in _section.OptionalMembers)
        {
            if (!IsAtOrBelow(key, member))
            {
                continue;
            }

            if (string.Equals(key, member, StringComparison.Ordinal))
            {
                return true;
            }

            if (IsSoleKeyBelow(key, member))
            {
                return true;
            }
        }

        foreach (string whole in _section.WholeObjects)
        {
            if (IsBelow(key, whole))
            {
                return false;
            }
        }

        return true;
    }

    // The key is the only declared key at or below the member: the member
    // is then given by the key alone, so the key alone may be left out.
    private bool IsSoleKeyBelow(string key, string member)
    {
        string? sole = null;
        foreach (SettingDeclaration declaration in _section.Keys)
        {
            if (!IsAtOrBelow(declaration.Key, member))
            {
                continue;
            }

            if (sole is not null)
            {
                return false;
            }

            sole = declaration.Key;
        }

        return string.Equals(sole, key, StringComparison.Ordinal);
    }

    // The path of a key in the report: the key inside the section with the
    // name of the section in front of it.
    private string KeyPath(string key) => _section.Name + "." + key;

    private static string Entry(string key, int index) => key + "[" + index.ToString(CultureInfo.InvariantCulture) + "]";

    // The key is the dotted prefix of a declared leaf, so the reader walks
    // into it instead of reading it as a value.
    private bool IsPrefix(string key)
    {
        string prefix = key + ".";
        foreach (string declared in _declarations.Keys)
        {
            if (declared.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string IntMessage(IntSetting setting)
    {
        string min = setting.Min.ToString(CultureInfo.InvariantCulture);
        string max = setting.Max.ToString(CultureInfo.InvariantCulture);
        return $"The key '{setting.Key}' must be an integer between {min} and {max} inclusive; {max} is the ceiling.";
    }

    // The value is above the ceiling. When the ceiling is the default of
    // the declaration, there is no room above it at all: the setting may
    // only be lowered, and the message says so.
    private static string AboveCeilingMessage(IntSetting setting)
    {
        if (setting.Max != setting.Default)
        {
            return IntMessage(setting);
        }

        string min = setting.Min.ToString(CultureInfo.InvariantCulture);
        string max = setting.Default.ToString(CultureInfo.InvariantCulture);
        string reference = setting.Reference is null ? string.Empty : " (" + setting.Reference + ")";
        return "The key '" + setting.Key + "' has no ceiling above its default " + max + reference + "; it may only be lowered, down to " + min + ".";
    }

    private static string ChoiceMessage(ChoiceSetting setting)
        => "The key '" + setting.Key + "' must be one of: " + string.Join(", ", setting.Values) + ".";
}
