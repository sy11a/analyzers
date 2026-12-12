namespace Sy11aTemplateNamespace;

public static class Sy11aCommandNameHandler
{
    public static Task HandleAsync(Sy11aCommandName command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(command);
        return Task.CompletedTask;
    }
}
