namespace Sy11a.Lint.Report;

// The answer: the lowercase hex SHA-256 for Hashed, the link count for SecondName.
internal readonly record struct SingleNameFileHash(SingleNameFileKind Kind, string? Sha256, uint Names);
