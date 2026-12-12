namespace Sy11aTemplateNamespace;

public static class Sy11aQueryNameHandler
{
    public static Task<Sy11aQueryNameResult> HandleAsync(Sy11aQueryName query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(query);
        return Task.FromResult(new Sy11aQueryNameResult());
    }
}
