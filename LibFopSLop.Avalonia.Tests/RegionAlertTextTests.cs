using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Tests;

public sealed class RegionAlertTextTests
{
    private static SimulatorAlertEvent Alert(string message, string? name = null, bool modal = false, params (string Key, string Value)[] parameters) =>
        new(message, modal, false, name is null ? [] : [new SimulatorAlertInfo(name, string.Empty) { Parameters = parameters.ToDictionary(static item => item.Key, static item => item.Value) }]);

    [Theory]
    [InlineData("Can't rez here.", "Can't rez here.")]
    [InlineData("/Region restart cancelled.", "Region restart cancelled.")]
    [InlineData("ALERT: NotAgeVerified", "The location you're trying to visit is restricted to residents age 18 and over.")]
    [InlineData("NOTIFY: LandPassExpireSoon", "Land Pass Expire Soon")]
    [InlineData("Autopilot canceled", null)]
    [InlineData("", null)]
    public void PlainAlerts(string message, string? expected) => Assert.Equal(expected, RegionAlertText.Read(Alert(message)));

    [Fact]
    public void NamedAlerts()
    {
        Assert.Null(RegionAlertText.Read(Alert("You joined.", "JoinGroupSuccess")));
        Assert.Null(RegionAlertText.Read(Alert("You left.", "GroupDepart")));
        Assert.Equal("Unable to join group: it is full", RegionAlertText.Read(Alert("Failed.", "JoinGroupError", false, ("reason", "it is full"))));
        Assert.Equal("Failed.", RegionAlertText.Read(Alert("Failed.", "JoinGroupError")));
        Assert.Equal("Unable to join group: you are already a member.", RegionAlertText.Read(Alert("Failed.", "JoinGroupError"), isInGroup: true));
        Assert.Equal("Own text.", RegionAlertText.Read(Alert("Own text.", "SitFailCantMove")));
        Assert.Equal("Sit Fail Cant Move", RegionAlertText.Read(Alert("", "SitFailCantMove")));
    }

    [Fact]
    public void OnlyARefusalForTheRatingHasOne()
    {
        Assert.Equal(MaturityPreference.Adult, RegionAlertText.RefusedRating(Alert("No.", "RegionEntryAccessBlocked", false, ("_region_access", "42"))));
        Assert.Equal(MaturityPreference.Mature, RegionAlertText.RefusedRating(Alert("No.", "LandBuyAccessBlocked", false, ("_region_access", "21"))));
        Assert.Null(RegionAlertText.RefusedRating(Alert("No.", "RegionEntryAccessBlocked")));
        Assert.Null(RegionAlertText.RefusedRating(Alert("No.", "SitFailCantMove", false, ("_region_access", "42"))));
    }

    [Fact]
    public void TheTextSaysWhetherThePreferenceIsTheReason()
    {
        Assert.Contains("only allow up to General", RegionAlertText.RefusalText("Isle", MaturityPreference.Mature, MaturityPreference.Pg, MaturityPreference.Adult));
        Assert.Contains("for adults only", RegionAlertText.RefusalText("Isle", MaturityPreference.Adult, MaturityPreference.Mature, MaturityPreference.Mature));
        Assert.Contains("although your preferences allow it", RegionAlertText.RefusalText("Isle", MaturityPreference.Mature, MaturityPreference.Adult, MaturityPreference.Adult));
    }
}
