namespace KsefCli.Tests;

public class PollingTests
{
    [Theory]
    [InlineData(0, 200)]
    [InlineData(600, 200)]
    [InlineData(3000, 1000)]
    [InlineData(60000, 4000)]
    public void Next_GrowsWithElapsedTime(int elapsedMs, int expectedMs) =>
        Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), Polling.Next(TimeSpan.FromMilliseconds(elapsedMs)));

    [Fact]
    public void Next_StaysUnderKsefLimitOf30RequestsPerMinute()
    {
        // Najgorszy przypadek: odpowiedzi bez opóźnienia, status sprawdzany aż do upływu minuty.
        int requests = 1;
        for (TimeSpan at = Polling.Next(TimeSpan.Zero); at < TimeSpan.FromMinutes(1); at += Polling.Next(at))
        {
            requests++;
        }
        Assert.InRange(requests, 10, 29);
    }
}
