namespace BannedSymbolsXunit3Project;

internal static class RetryUsage
{
    [NUnit.Framework.Retry(2)]
    public static void NUnitRetry()
    {
    }

    [Microsoft.VisualStudio.TestTools.UnitTesting.Retry(2)]
    public static void MsTestRetry()
    {
    }
}
