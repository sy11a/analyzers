[assembly: CLSCompliant(false)]

namespace BannedSymbolsXunit3Project;

internal static class Usage
{
    public static string[] Names()
    {
        return
        [
            Moq.Mock.Name,
            NSubstitute.Substitute.Name,
            FakeItEasy.A.Name,
            Telerik.JustMock.Mock.Name,
            FluentAssertions.AssertionScope.Name,
            AwesomeAssertions.AssertionScope.Name,
            Shouldly.ShouldlyExtensions.Name,
            NFluent.Check.Name,
            VerifyXunit.Verifier.Name,
            VerifyTests.VerifySettings.Name,
            Snapshooter.Snapshot.Name,
            xRetry.RetryFact.Name,
        ];
    }
}
