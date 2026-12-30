using KsefCli.Commands;

namespace KsefCli.Tests;

public class StatusExitCodeTests
{
    [Theory]
    [InlineData("AVAILABLE", false, 0)]
    [InlineData("MAINTENANCE", false, 3)]
    [InlineData("FAILURE", false, 3)]
    [InlineData("TOTAL_FAILURE", false, 3)]
    [InlineData("COŚ_NOWEGO", false, 3)]
    [InlineData(null, false, 3)]
    [InlineData("AVAILABLE", true, 1)]
    [InlineData("MAINTENANCE", true, 1)]
    [InlineData(null, true, 1)]
    public void ExitCode_FollowsLighthouse(string? status, bool connectionFailed, int expected) =>
        Assert.Equal(expected, StatusCommand.ExitCode(status, connectionFailed));

    [Fact]
    public async Task UnknownOption_IsUsageError()
    {
        using TempDir dir = new();

        CliResult result = await Ksef.RunAsync(dir.Path, "status", "--jsn");

        Assert.Equal(2, result.ExitCode);
    }
}
