using System.Globalization;

namespace Sy11a.Gate.Settings;

// The effective settings of one section: what every declared key is worth
// after the repository file was read. Decision 0010 lets a repository move a
// value inside the ceiling the package fixes, so the loader hands over the
// values it read and this class keeps them next to the declaration they
// belong to. The values are plain records and not a serialised bag, because
// the gate ships as AOT and no reflection may be needed to read a setting.
public sealed class GateSettings
{
    private readonly IReadOnlyDictionary<string, SettingDeclaration> _declarations;
    private readonly Dictionary<string, SettingValue> _values;
    private readonly HashSet<string> _given;

    internal GateSettings(SettingsSection section, IReadOnlyDictionary<string, SettingValue> values)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(values);

        Section = section;
        _declarations = section.ByKey;
        _values = ReadValues(section, _declarations, values);
        _given = ReadGiven(section, values);
        Deviations = ReadDeviations(section, _values);
    }

    // The section these settings belong to.
    public SettingsSection Section { get; }

    // Every setting the repository file moved away from its default, in
    // declaration order. Decision 0010 puts them in the report header, so a
    // reviewer sees the drift of a repository without reading its file. The
    // values are the shared report record (ReportSetting), so the loader and
    // the report speak of a setting in one way and the header line is built
    // here, once.
    public IReadOnlyList<ReportSetting> Deviations { get; }

    // The state of a repository that has no settings file, and the state a
    // file leaves the keys it does not mention in.
    public static GateSettings Defaults(SettingsSection section)
    {
        Dictionary<string, SettingValue> noValues = [with(StringComparer.Ordinal)];
        return new GateSettings(section, noValues);
    }

    // The allowPaths entries of the section (case 0013 R-030): every entry
    // the repository file declared.
    public IReadOnlyList<SettingAllowPath> GetAllowPaths(string key)
    {
        SettingValue.AllowPaths value = Read<SettingValue.AllowPaths>(key, "a list of allow entries");
        return value.Value;
    }

    public int GetInt(string key)
        => Read<SettingValue.Number>(key, "an integer").Value;

    // Null when the file did not set the key and the default of the
    // declaration is auto: the gate decides the value then.
    public bool? GetBool(string key)
        => Read<SettingValue.Flag>(key, "a boolean").Value;

    public string GetChoice(string key)
        => Read<SettingValue.Choice>(key, "a choice").Value;

    // Null when the path is not set: the gate resolves an automatic value
    // then (the repository's own knowledge root, for example).
    public string? GetPath(string key)
        => Read<SettingValue.FilePath>(key, "a path").Value;

    public IReadOnlyList<string> GetStrings(string key)
        => Read<SettingValue.TextList>(key, "a list of strings").Value;

    public IReadOnlyList<SettingPathPair> GetPathPairs(string key)
        => Read<SettingValue.PairList>(key, "a list of path pairs").Value;

    // The value of one key, read as the kind the getter asks for. A value
    // of another kind than the one the getter asks for is refused here, so
    // every getter reads the value in one way.
    private T Read<T>(string key, string kind)
        where T : SettingValue
    {
        SettingValue value = Value(key);
        return value is T typed ? typed : throw Mismatch(key, kind);
    }

    // True when the file gave the key. Both forms of the key are accepted:
    // the key inside the section ("releasePlease") and the full one
    // ("git.releasePlease"). The gate needs the difference between a list
    // the file does not mention and an empty list the file writes.
    public bool IsSet(string key)
    {
        string local = DeclaredKey(key);
        return _given.Contains(local);
    }

    // The effective value of one key. Both forms of the key are accepted:
    // the declaration knows the key inside the section
    // ("sessionBudgetBytes.claude"), the file and the report know the full
    // one ("docs.sessionBudgetBytes.claude").
    private SettingValue Value(string key)
    {
        string local = DeclaredKey(key);
        return _values[local];
    }

    // The key inside the section, refused when the section does not declare
    // it: a caller that names a key nobody declared has a bug, not a value.
    private string DeclaredKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        string local = LocalKey(Section, key);
        if (!_declarations.ContainsKey(local))
        {
            throw new ArgumentException(
                "The settings key '" + key + "' is not declared in the section '" + Section.Name + "'.",
                nameof(key));
        }

        return local;
    }

    // The effective value of every declared key: the value the file gave, or
    // the default when the file did not mention the key. A value of another
    // kind than its declaration is refused here, so the class never holds a
    // value that a getter cannot read.
    private static Dictionary<string, SettingValue> ReadValues(
        SettingsSection section,
        IReadOnlyDictionary<string, SettingDeclaration> declarations,
        IReadOnlyDictionary<string, SettingValue> given)
    {
        Dictionary<string, SettingValue> effective = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, SettingDeclaration> pair in declarations)
        {
            effective[pair.Key] = DefaultValue(pair.Value);
        }

        foreach (KeyValuePair<string, SettingValue> pair in given)
        {
            string key = LocalKey(section, pair.Key);
            if (!declarations.TryGetValue(key, out SettingDeclaration? declaration))
            {
                throw new ArgumentException(
                    "The settings key '" + pair.Key + "' is not declared in the section '" + section.Name + "'.",
                    nameof(given));
            }

            effective[key] = Typed(declaration, pair.Value);
        }

        return effective;
    }

    // The keys the file gave, by the key inside the section. The keys the
    // file did not mention keep the default of their declaration, and the
    // gate tells the two apart with IsSet.
    private static HashSet<string> ReadGiven(
        SettingsSection section,
        IReadOnlyDictionary<string, SettingValue> given)
    {
        HashSet<string> keys = [with(StringComparer.Ordinal)];
        foreach (string key in given.Keys)
        {
            keys.Add(LocalKey(section, key));
        }

        return keys;
    }

    // The default of a declaration. A path has no default value: unset, the
    // gate resolves an automatic one, and the report shows that as "auto".
    // A flag has none either when its default is auto.
    private static SettingValue DefaultValue(SettingDeclaration declaration)
    {
        return declaration switch
        {
            IntSetting intSetting => new SettingValue.Number(intSetting.Default),
            BoolSetting boolSetting => new SettingValue.Flag(boolSetting.Default),
            ChoiceSetting choiceSetting => new SettingValue.Choice(choiceSetting.Default),
            PathSetting => new SettingValue.FilePath(Value: null),
            StringListSetting => new SettingValue.TextList([]),
            PathPairListSetting => new SettingValue.PairList([]),
            AllowPathsSetting => new SettingValue.AllowPaths([]),
            _ => throw new ArgumentException("The settings declaration has an unknown kind.", nameof(declaration)),
        };
    }

    private static SettingValue Typed(SettingDeclaration declaration, SettingValue value)
    {
        bool matches = declaration switch
        {
            IntSetting => value is SettingValue.Number,
            BoolSetting => value is SettingValue.Flag,
            ChoiceSetting => value is SettingValue.Choice,
            PathSetting => value is SettingValue.FilePath,
            StringListSetting => value is SettingValue.TextList,
            PathPairListSetting => value is SettingValue.PairList,
            AllowPathsSetting => value is SettingValue.AllowPaths,
            _ => false,
        };

        if (!matches)
        {
            throw new ArgumentException(
                "The value of the settings key '" + declaration.Key + "' has another kind than its declaration.",
                nameof(value));
        }

        return value;
    }

    // The deviations, in declaration order: one per key the file moved away
    // from its default. A list counts when it is not empty and a path when it
    // is set, because an empty list and an unset path are the defaults. A
    // flag with an auto default counts as soon as the file gives it a value,
    // because the gate would otherwise decide one.
    private static IReadOnlyList<ReportSetting> ReadDeviations(
        SettingsSection section,
        Dictionary<string, SettingValue> values)
    {
        List<ReportSetting> deviations = [];
        foreach (SettingDeclaration declaration in section.Keys)
        {
            SettingValue value = values[declaration.Key];
            if (!Differs(declaration, value))
            {
                continue;
            }

            string defaultText = Render(DefaultValue(declaration));
            string valueText = Render(value);
            deviations.Add(new ReportSetting(
                section.Name + "." + declaration.Key,
                defaultText,
                valueText,
                Ceiling(declaration),
                HeaderLine(declaration, defaultText, valueText)));
        }

        return deviations;
    }

    // The header line of the report: "session budget (claude) 32768 → 49152
    // bytes". The unit comes last, because the label already says what the
    // number is.
    private static string HeaderLine(SettingDeclaration declaration, string defaultText, string valueText)
    {
        string line = declaration.Label + " " + defaultText + " → " + valueText;
        return declaration.Unit is null ? line : line + " " + declaration.Unit;
    }

    private static bool Differs(SettingDeclaration declaration, SettingValue value)
    {
        return declaration switch
        {
            IntSetting intSetting => value is SettingValue.Number number && number.Value != intSetting.Default,
            BoolSetting boolSetting => value is SettingValue.Flag flag && flag.Value != boolSetting.Default,
            ChoiceSetting choiceSetting => value is SettingValue.Choice choice
                && !string.Equals(choice.Value, choiceSetting.Default, StringComparison.Ordinal),
            PathSetting => value is SettingValue.FilePath path && path.Value is not null,
            StringListSetting => value is SettingValue.TextList list && list.Value.Count > 0,
            PathPairListSetting => value is SettingValue.PairList list && list.Value.Count > 0,
            AllowPathsSetting => value is SettingValue.AllowPaths list && list.Value.Count > 0,
            _ => false,
        };
    }

    // The value as the report shows it: an int in the invariant culture, a
    // bool as "true" or "false" ("auto" when the gate decides it), a choice
    // as it is, a path as it is ("auto" when it is not set), a list as
    // "[a, b]", a pair list as "[a ↔ b, c ↔ d]" and an allowPaths list as
    // "[glob (rule, rule; reason)]".
    private static string Render(SettingValue value)
    {
        return value switch
        {
            SettingValue.Number number => number.Value.ToString(CultureInfo.InvariantCulture),
            SettingValue.Flag flag => RenderFlag(flag),
            SettingValue.Choice choice => choice.Value,
            SettingValue.FilePath path => path.Value ?? "auto",
            SettingValue.TextList list => "[" + string.Join(", ", list.Value) + "]",
            SettingValue.PairList list => "[" + string.Join(", ", list.Value.Select(pair => pair.First + " ↔ " + pair.Second)) + "]",
            SettingValue.AllowPaths list => "[" + string.Join(", ", list.Value.Select(allow => allow.Path + " (" + string.Join(", ", allow.Rules) + "; " + allow.Reason + ")")) + "]",
            _ => throw new ArgumentException("The settings value has an unknown kind.", nameof(value)),
        };
    }

    // The flag as the report shows it: "true" or "false", and "auto" when
    // the gate decides the value.
    private static string RenderFlag(SettingValue.Flag flag)
    {
        if (flag.Value is not bool value)
        {
            return "auto";
        }

        return value ? "true" : "false";
    }

    // The ceiling is the package's own limit and only an int has one: a
    // choice is narrowed and a list only grows, so there is no number to
    // print next to them.
    private static string? Ceiling(SettingDeclaration declaration)
    {
        return declaration is IntSetting intSetting
            ? intSetting.Max.ToString(CultureInfo.InvariantCulture)
            : null;
    }

    private static string LocalKey(SettingsSection section, string key)
    {
        string prefix = section.Name + ".";
        return key.StartsWith(prefix, StringComparison.Ordinal) ? key[prefix.Length..] : key;
    }

    private static ArgumentException Mismatch(string key, string kind)
        => new("The settings key '" + key + "' is not " + kind + ".", nameof(key));
}
