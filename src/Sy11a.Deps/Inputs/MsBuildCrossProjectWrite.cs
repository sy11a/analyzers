namespace Sy11a.Deps.Inputs;

// One crossing task (issue #993, review 2026-10-30): ANY
// element inside a `Target` — any name, any case, any namespace prefix
// — that carries a `Projects` attribute, collected whatever its lists
// say, for the walks to judge by the allowlist contract
// (`CrossProjectWriteRules`): the task's name as written, the moniker
// it may name — the value of the last `TargetFramework`/
// `TargetFrameworks` pair of the one setting list the task binds,
// `Properties` — and null when the gate cannot read one literally: a
// parameter claimed under two spellings, or a setting list that
// carries an expansion token (review r40, M1 and M4), for MSBuild
// expands the tokens before the task parses the list; the raw
// `Projects` attribute as written (null when the element carries
// none); the raw text of the four property lists the contract judges
// — `Properties`, `AdditionalProperties`, `RemoveProperties`,
// `GlobalPropertiesToRemove`, each null when absent — beside whether
// the element carries a `TargetAndPropertyListSeparators` attribute
// and whether it claims one parameter under two spellings; and the
// element's place in the file and in the evaluation order. A record,
// because the document is data with value equality, and the resolver's
// judgment answers for the write whole. The tail parameters default,
// for the record's older six-field shape is the reader's own order.
internal sealed record MsBuildCrossProjectWrite(
    string Task,
    string? Moniker,
    string? Projects,
    string Path,
    int Line,
    int Order,
    string? Properties = null,
    string? AdditionalProperties = null,
    string? RemoveProperties = null,
    string? GlobalPropertiesToRemove = null,
    bool Separators = false,
    bool DuplicateParameters = false);
