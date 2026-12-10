using SpeakerBuddy.Core;

namespace SpeakerBuddy.Core.Tests;

public class PollTimingsTests
{
    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    [Theory]
    [InlineData(0, null)]
    [InlineData(999, null)]
    [InlineData(1000, "1-2 s")]
    [InlineData(1999, "1-2 s")]
    [InlineData(2000, "2-5 s")]
    [InlineData(4999, "2-5 s")]
    [InlineData(5000, "5 s or more")]
    [InlineData(60000, "5 s or more")]
    public void A_poll_from_1_s_on_is_slow_and_put_in_a_bucket(int ms, string? expected)
    {
        Assert.Equal(expected, PollTimings.SlowBucket(Ms(ms)));
    }

    [Fact]
    public void Without_polls_there_is_no_summary()
    {
        Assert.Null(new PollTimings().Summary());
    }

    [Fact]
    public void One_poll_is_median_p95_and_slowest()
    {
        var timings = new PollTimings();
        timings.Add(Ms(15.4), ok: true);

        Assert.Equal("show polls: 1, median 15 ms, p95 15 ms, slowest 15 ms, failed 0", timings.Summary());
    }

    [Fact]
    public void Two_polls_take_the_lower_as_median_and_the_higher_as_p95()
    {
        var timings = new PollTimings();
        timings.Add(Ms(40), ok: true);
        timings.Add(Ms(10), ok: true);

        Assert.Equal("show polls: 2, median 10 ms, p95 40 ms, slowest 40 ms, failed 0", timings.Summary());
    }

    [Fact]
    public void Median_and_p95_are_nearest_rank_over_all_polls()
    {
        // 1..100 ms: nearest rank gives the 50th and the 95th value
        var timings = new PollTimings();
        for (var ms = 100; ms >= 1; ms--)
        {
            timings.Add(Ms(ms), ok: true);
        }

        Assert.Equal("show polls: 100, median 50 ms, p95 95 ms, slowest 100 ms, failed 0", timings.Summary());
    }

    [Fact]
    public void Failed_polls_count_in_the_timings_and_separately()
    {
        var timings = new PollTimings();
        timings.Add(Ms(12), ok: true);
        timings.Add(Ms(3), ok: false);
        timings.Add(Ms(1500), ok: false);

        Assert.Equal("show polls: 3, median 12 ms, p95 1500 ms, slowest 1500 ms, failed 2", timings.Summary());
    }

    [Fact]
    public void Clear_starts_the_next_show_empty()
    {
        var timings = new PollTimings();
        timings.Add(Ms(12), ok: false);
        timings.Clear();

        Assert.Null(timings.Summary());
        timings.Add(Ms(20), ok: true);
        Assert.Equal("show polls: 1, median 20 ms, p95 20 ms, slowest 20 ms, failed 0", timings.Summary());
    }
}
