using SwitchVisualMap.Services;

namespace SwitchVisualMap.Tests;

public class DisplayScalingTests
{
    [Fact]
    public void EveryMonitorIsListedWhenAnyOfThemIsScaled()
    {
        const string json = """[{"name":"eDP-1","scale":1.25},{"name":"HDMI-A-1","scale":1.0}]""";

        Assert.Equal("eDP-1=1.25;HDMI-A-1=1", DisplayScaling.ScreenFactors(json));
    }

    [Fact]
    public void NothingIsSetOnAnUnscaledDesktop() =>
        Assert.Null(DisplayScaling.ScreenFactors("""[{"name":"DP-1","scale":1.0}]"""));

    [Theory]
    [InlineData("""{"option":"x","bool":true}""", true)]
    [InlineData("""{"option":"x","int":1}""", true)]
    [InlineData("""{"option":"x","bool":false}""", false)]
    public void ReadsTheZeroScalingOption(string json, bool expected) =>
        Assert.Equal(expected, DisplayScaling.IsZeroScalingForced(json));
}
