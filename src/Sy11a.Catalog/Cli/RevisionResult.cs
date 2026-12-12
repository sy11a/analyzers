namespace Sy11a.Catalog.Cli;

// FetchedRepository is set only by the pinned fetch (#913): the gate-owned
// bare repository the corpus host's objects were fetched into. The commit
// is archived from there, not from the clone at the entry's path, and the
// caller deletes the directory when the extraction is done
// (CorpusRevision.DeleteFetchedRepository).
internal readonly record struct RevisionResult(string? Sha, string? Error, string? FailureStatus, string? FetchedRepository = null)
{
    public bool IsSuccess => Sha is not null;

    public static RevisionResult Resolved(string sha) => new(Sha: sha, Error: null, FailureStatus: null);
    public static RevisionResult Fetched(string sha, string fetchedRepository) => new(Sha: sha, Error: null, FailureStatus: null, FetchedRepository: fetchedRepository);
    public static RevisionResult FetchFailed(string error) => new(Sha: null, Error: error, FailureStatus: "fetch-failed");
    public static RevisionResult RefNotFound(string error) => new(Sha: null, Error: error, FailureStatus: "ref-not-found");
}
