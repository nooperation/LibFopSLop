using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ErrorTextTests
{
    [Theory]
    [InlineData("InventoryItemNotFound", "The operation failed: inventory item not found.")]
    [InlineData("Failed", "Failed")]
    [InlineData("The script may not be read.", "The script may not be read.")]
    public void ALibraryCodeIsPutIntoWords(string message, string expected)
    {
        Assert.Equal(expected, ErrorText.Describe(new InvalidOperationException(message)));
    }

    [Theory]
    [InlineData("GroupJoinRefused", "did not let you in")]
    [InlineData("GroupMembershipLimitReached", "Leave one first")]
    [InlineData("GroupJoinInsufficientFunds", "enough L$")]
    public void WhyAGroupWasNotJoinedIsToldPlainly(string code, string expected)
    {
        Assert.Contains(expected, ErrorText.Describe(new GroupException(code)), StringComparison.Ordinal);
    }

    [Fact]
    public void StaleLandmarkReasonExplainsTheMissingRegion()
    {
        var text = ErrorText.Describe(new RemoteTeleportException("RemoteTeleportFailed", "no_host"));

        Assert.Contains("Unable to find the destination region", text);
        Assert.Contains("no longer exist", text);
    }

    [Fact]
    public void ReadableTeleportDetailIsPreserved()
    {
        var text = ErrorText.Describe(new RemoteTeleportException(
            "RemoteTeleportFailed",
            "Blocked from Test Region"));

        Assert.Equal("Blocked from Test Region", text);
    }

    [Fact]
    public void ARegionThatDoesNotLetYouInIsNotTheLoginService()
    {
        var text = ErrorText.Describe(new ConnectionException(
            ConnectionStage.LoginAccepted,
            nameof(GridErrorCode.HttpFailure),
            new GridException(GridErrorCode.HttpFailure, httpStatus: 404)));

        Assert.Contains("another place to start", text);
        Assert.Contains("404", text);
    }

    [Theory]
    [InlineData("MoneyTransferTimeout")]
    [InlineData("MoneyTransferClosed")]
    [InlineData("ObjectBuyTimeout")]
    public void WhereMoneyMayHaveGoneTheBalanceIsToBeLookedAtFirst(string code) =>
        Assert.Contains("your balance", ErrorText.Describe(new MoneyException(code)));

    [Fact]
    public void ARefusedPaymentSaysThatNothingWasPaid() =>
        Assert.Contains("Nothing was paid", ErrorText.Describe(new MoneyException("MoneyTransferFailed")));

    [Fact]
    public void MissingLandmarkRegionExplainsTheTimeout()
    {
        var text = ErrorText.Describe(new RegionException("RegionHandleTimeout"));

        Assert.Contains("did not respond", text);
        Assert.Contains("no longer exists", text);
    }
}
