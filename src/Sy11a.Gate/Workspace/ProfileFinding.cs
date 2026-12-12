using System.Text.Json.Serialization;

namespace Sy11a.Gate.Workspace;

// One finding of the profile report: the pipeline's Finding with its path
// made repository-relative and '/'-separated, in the form the JSON and the
// Markdown lines share. Symbol and BodyHash are the verdict-shaped identity
// of the member the finding sits in (case 0006 R-080/R-082): they are set
// on failing findings the lint profile pass could resolve, and copied by
// an agent into <ws>/verdicts.proposed.yaml. Kind and Effect are set on
// warnings (the rule-kind "consistency"/"quality" and the rule-effect
// "warn", 0006 step 4) and on failing findings whose id has no kind
// ("unknown"/"block"), so a report whose every id is known serialises
// byte-identically to today's schema-1 baseline. Symbol, BodyHash, Kind
// and Effect are omitted when null so a report without verdicts,
// warnings or unknown ids serialises byte-identically to the schema-1
// baseline.
public sealed record ProfileFinding(
    string RuleId,
    string Level,
    string Message,
    string Path,
    int StartLine,
    int StartColumn,
    int EndLine,
    int EndColumn,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Symbol = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BodyHash = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Effect = null);
