using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SignInTroubleTests
{
    private static readonly DateTimeOffset s_now = new(2019, 3, 3, 10, 12, 0, TimeSpan.Zero);

    private static string? Describe(GridException cause, InternetState internet = InternetState.Internet, ConnectionStage stage = ConnectionStage.Authenticating) =>
        SignInTrouble.Describe(new ConnectionException(stage, cause.Code.ToString(), cause), internet, s_now);

    private static GridException Transport(HttpRequestError? error, CertificateFault fault = CertificateFault.None) =>
        new(GridErrorCode.TransportFailure, requestError: error) { CertificateFault = fault };

    [Fact]
    public void EachCauseHasItsOwnText()
    {
        Assert.Contains("2019", Describe(Transport(HttpRequestError.SecureConnectionError, CertificateFault.Date)));
        Assert.Contains("password was not sent", Describe(Transport(HttpRequestError.SecureConnectionError, CertificateFault.Stranger)));
        Assert.Contains("not connected to any network", Describe(Transport(HttpRequestError.NameResolutionError), InternetState.NoNetwork));
        Assert.Contains("no internet", Describe(Transport(HttpRequestError.NameResolutionError), InternetState.NoInternet));
        Assert.Contains("was not found", Describe(Transport(HttpRequestError.NameResolutionError)));
        Assert.Contains("in time", Describe(Transport(null)));
        Assert.Contains("firewall", Describe(Transport(HttpRequestError.ConnectionError)));
        Assert.Contains("503", Describe(new GridException(GridErrorCode.HttpFailure, httpStatus: 503)));
        Assert.Contains("web browser", Describe(new GridException(GridErrorCode.InvalidLoginResponse)));
    }

    [Fact]
    public void WhatTheGridSaysItselfIsLeftAlone()
    {
        Assert.Null(Describe(new GridException(GridErrorCode.LoginRejected) { ServerMessage = "Wrong password." }, InternetState.NoInternet));
        Assert.Null(Describe(new GridException(GridErrorCode.HttpFailure, httpStatus: 404), stage: ConnectionStage.LoginAccepted));
    }

    [Fact]
    public void ARegionThatStaysSilentPointsToTheFirewall()
    {
        Assert.Contains("UDP", SignInTrouble.Describe(new ConnectionException(ConnectionStage.SeedGranted, "CircuitAckTimeout"), InternetState.Internet, s_now));
        Assert.Contains("12043", Describe(Transport(HttpRequestError.ConnectionError), stage: ConnectionStage.LoginAccepted));
    }

    [Theory]
    [InlineData(23, "23 min slow")]
    [InlineData(-125, "2 h 5 min fast")]
    [InlineData(4320, "3 days slow")]
    public void TheClockIsDescribed(int minutes, string expected)
    {
        Assert.Contains(expected, MainViewModel.DescribeClock(TimeSpan.FromMinutes(minutes)));
    }

    [Fact]
    public void TheSystemAnswersWhetherThereIsInternet()
    {
        Assert.True(Enum.IsDefined(InternetAccess.Look()));
    }
}
