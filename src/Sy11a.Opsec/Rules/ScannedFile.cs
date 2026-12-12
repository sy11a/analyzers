namespace Sy11a.Opsec.Rules;

// One file under scan, as a rule reads it (R-003, R-004): the path exactly as git printed it
// (repository-relative, '/'-separated - the path a rule matches), the path as any report
// shows it (masked, every matched span `***`), and the content - the decoded text of the
// blob when it has one, and its raw bytes beside it when it is binary or was decoded
// totally (R-012: a blob with no NUL that strict UTF-8 refuses is text for the rules and
// keeps its bytes for the fragment scan).
internal sealed record ScannedFile(string Path, string ShownPath, string? Text, byte[]? Bytes);
