using SwitchVisualMap.Services;

namespace SwitchVisualMap.Tests;

public class CliOutputTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   \r\n")]
    [InlineData("% Invalid input detected at '^' marker.")]
    [InlineData("show foo\r\n% Incomplete command.\r\nSwitch#")]
    [InlineData("% Ambiguous command:  \"sh\"")]
    [InlineData("% CDP is not enabled")]
    [InlineData("Unrecognized command")]
    public void ErrorOutput_IsDetected(string output) =>
        Assert.True(CliOutput.IsErrorResponse(output));

    [Theory]
    // The old check matched any "% " anywhere, so legitimate output containing a percentage was treated as an error.
    [InlineData("CPU utilization for five seconds: 5%/0%; one minute: 3%; five minutes: 2%")]
    [InlineData("Gi1/0/1   connected  trunk  a-full a-1000  Output 100% utilised")]
    [InlineData("Device ID: Switch2\r\nInterface: GigabitEthernet1/0/1")]
    // Syslog noise interleaved in output starts with '%' but is not a command error
    [InlineData("%LINK-3-UPDOWN: Interface GigabitEthernet1/0/5, changed state to up\r\nDevice ID: X")]
    [InlineData("%LINK-W-Down:  gi1/0/7\r\nDevice ID: X")]
    public void NormalOutput_IsNotAnError(string output) =>
        Assert.False(CliOutput.IsErrorResponse(output));
}
