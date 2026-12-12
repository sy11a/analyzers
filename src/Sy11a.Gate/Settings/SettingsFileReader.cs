using System.Globalization;
using System.Text.Json;

namespace Sy11a.Gate.Settings;

// The reader of the envelope of the settings file: the schema version, the
// optional `$schema` and the sections. Only the section the gate owns is
// read further; another known section belongs to its own gate, and this
// reader leaves it alone instead of refusing what it cannot know.
internal sealed class SettingsFileReader
{
    private readonly JsonElement _root;
    private readonly SettingsSection _section;
    private readonly ISettingsRepository _repository;
    private readonly List<SettingsError> _errors = [];
    private readonly Dictionary<string, SettingValue> _values = [with(StringComparer.Ordinal)];
    private bool _hasSchemaVersion;
    private bool _schemaVersionIsValid;
    private JsonElement? _ownSection;

    public SettingsFileReader(JsonElement root, SettingsSection section, ISettingsRepository repository)
    {
        _root = root;
        _section = section;
        _repository = repository;
    }

    public IReadOnlyList<SettingsError> Errors => _errors;

    // The values of the section the file gave, by the key inside it.
    public IReadOnlyDictionary<string, SettingValue> Values => _values;

    public void Read()
    {
        if (_root.ValueKind is not JsonValueKind.Object)
        {
            _errors.Add(new SettingsError("$", "The settings file must hold an object."));
            return;
        }

        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (JsonProperty property in _root.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                _errors.Add(new SettingsError(property.Name, SettingsProblems.RepeatedKey(property.Name)));
                continue;
            }

            ReadProperty(property);
        }

        if (!_hasSchemaVersion)
        {
            _errors.Add(new SettingsError("$", "The settings file must have the key 'schemaVersion'."));
            return;
        }

        if (!_schemaVersionIsValid)
        {
            return;
        }

        // The envelope is sound, so the section of this gate is read against
        // its declaration. An envelope with a problem stops here: the
        // problems of the section would only be noise next to it.
        ReadOwnSection();
    }

    // The section of this gate, read against the declaration of the
    // section. The file may leave the section out; the defaults then stand.
    private void ReadOwnSection()
    {
        if (_ownSection is null)
        {
            return;
        }

        SettingsSectionReader reader = new(_section, _repository);
        reader.Read(_ownSection.Value);
        _errors.AddRange(reader.Errors);
        foreach (KeyValuePair<string, SettingValue> pair in reader.Values)
        {
            _values[pair.Key] = pair.Value;
        }
    }

    // One top-level key of the envelope.
    private void ReadProperty(JsonProperty property)
    {
        switch (property.Name)
        {
            case "$schema":
                {
                    ReadSchema(property.Value);
                    break;
                }

            case "schemaVersion":
                {
                    ReadSchemaVersion(property.Value);
                    break;
                }

            default:
                {
                    ReadSection(property);
                    break;
                }
        }
    }

    // The `$schema` key names the JSON Schema of the file. It is a hint for
    // the reader of the repository, so the gate only refuses a value that
    // is not a string.
    private void ReadSchema(JsonElement value)
    {
        if (value.ValueKind is JsonValueKind.String)
        {
            return;
        }

        _errors.Add(new SettingsError("$", "The key '$schema' must be a string."));
    }

    // The schema version: the one integer the gate understands. A version
    // this gate does not know is refused, because the file may hold keys
    // the gate would read wrongly.
    private void ReadSchemaVersion(JsonElement value)
    {
        _hasSchemaVersion = true;
        if (value.ValueKind is not JsonValueKind.Number
            || !value.TryGetInt32(out int version)
            || version != SettingsFile.SchemaVersion)
        {
            _errors.Add(new SettingsError(
                "$",
                "The key 'schemaVersion' must be the integer " + SettingsFile.SchemaVersion.ToString(CultureInfo.InvariantCulture) + "."));
            return;
        }

        _schemaVersionIsValid = true;
    }

    // One section of the envelope: a known section must be an object, and
    // the section of this gate is read against its declaration.
    private void ReadSection(JsonProperty property)
    {
        if (!SettingsFile.KnownSections.Contains(property.Name, StringComparer.Ordinal))
        {
            _errors.Add(new SettingsError(property.Name, "The key '" + property.Name + "' is an unknown section."));
            return;
        }

        if (property.Value.ValueKind is not JsonValueKind.Object)
        {
            _errors.Add(new SettingsError(property.Name, "The section '" + property.Name + "' must be an object."));
            return;
        }

        if (!string.Equals(property.Name, _section.Name, StringComparison.Ordinal))
        {
            return;
        }

        _ownSection = property.Value;
    }
}
