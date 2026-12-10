using SpeakerBuddy.Core;

namespace SpeakerBuddy.Core.Tests;

public class AutoStartTests
{
    private const string Key = "talk.pptx";

    private static readonly TimerStatusLine Fresh = new(0, false, true);
    private static readonly TimerStatusLine Running = new(1, true, false);
    private static readonly TimeOnly HalfPastTwo = new(14, 30);

    private const string NotFirstSlide = "no clock start on a slide change in this show: not on the first visible slide";
    private const string Firmware = "timer firmware without auto-start, tap to start the clock";
    private const string LatchSet = "clock running, no laptop start until 30 min without a show or a tray change";
    private const string LatchReason =
        "first slide change, clock not started by laptop: clock already used since the last 30 min without a show";

    // Advances the monotonic and the wall clock together, unless a test moves them apart
    private sealed class Driver(DateTime start, bool enabled = true)
    {
        public AutoStart Trigger { get; } = new(enabled);
        public TimeSpan Monotonic { get; set; } = TimeSpan.FromHours(1);
        public DateTime Wall { get; set; } = start;
        public List<string> Log { get; } = [];
        public int Sends { get; private set; }
        public int TrayGeneration { get; set; }

        public AutoStartResult Tick(
            AutoStartShow? show, TimerStatusLine? status, TimeOnly? tray = null, double seconds = 0.25,
            double? wallSeconds = null)
        {
            Monotonic += TimeSpan.FromSeconds(seconds);
            Wall += TimeSpan.FromSeconds(wallSeconds ?? seconds);
            var result = Trigger.Tick(new AutoStartInput(Monotonic, Wall, show, status, tray, TrayGeneration));
            Log.AddRange(result.LogLines);
            if (result.SendStart)
            {
                Sends++;
            }

            return result;
        }

        // Ticks for the given seconds with the same inputs
        public void Run(double seconds, AutoStartShow? show, TimerStatusLine? status, TimeOnly? tray = null)
        {
            for (var t = 0.0; t < seconds; t += 0.25)
            {
                Tick(show, status, tray);
            }
        }
    }

    private static DateTime At(int hour, int minute, double second = 0) =>
        new DateTime(2026, 12, 9, hour, minute, 0).AddSeconds(second);

    private static AutoStartShow Show(
        int slide, int number = 1, TimeOnly? notes = null, bool stale = false, string key = Key, int first = 1) =>
        new(number, key, slide, first, stale, notes is { } time ? new SessionStart(3, time) : null);

    [Fact]
    public void A_start_time_crossed_between_two_ticks_fires_once()
    {
        var driver = new Driver(At(14, 29, 58));
        var show = Show(1, notes: new TimeOnly(14, 30));

        driver.Tick(show, Fresh);
        Assert.Equal(0, driver.Sends);
        Assert.Contains("session start 14:30 from the notes on slide 3", driver.Log);

        driver.Run(2, show, Fresh);
        Assert.Equal(1, driver.Sends);

        driver.Run(0.5, show, Running);
        Assert.Contains("timer running after start sent (time)", driver.Log);

        driver.Run(120, show, Running);
        Assert.Equal(1, driver.Sends);
    }

    [Fact]
    public void A_start_time_already_past_at_the_show_start_falls_back_to_the_slide_rule()
    {
        var driver = new Driver(At(14, 35));
        var notes = new TimeOnly(14, 30);

        driver.Run(5, Show(1, notes: notes), Fresh);
        Assert.Equal(0, driver.Sends);
        Assert.Contains(
            "start time 14:30 already past when the show started, the first slide change starts the clock", driver.Log);

        Assert.True(driver.Tick(Show(2, notes: notes), Fresh).SendStart);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(59.9, true)]
    [InlineData(60, false)]
    public void A_start_time_known_late_fires_only_within_60_s(double secondsPast, bool fires)
    {
        var driver = new Driver(At(14, 30, secondsPast - 0.25));

        Assert.Equal(fires, driver.Tick(Show(1, notes: new TimeOnly(14, 30)), Fresh).SendStart);
    }

    [Fact]
    public void A_crossing_seen_60_s_or_more_late_is_a_missed_start()
    {
        var driver = new Driver(At(14, 29, 50));
        var show = Show(1, notes: new TimeOnly(14, 30));
        driver.Tick(show, Fresh);

        // The laptop slept over the start time: the next tick is 70 s later
        driver.Tick(show, Fresh, seconds: 70);

        Assert.Equal(0, driver.Sends);
        Assert.Contains(
            "start time 14:30 missed by a gap between two checks, the first slide change starts the clock", driver.Log);
        Assert.True(driver.Tick(Show(2, notes: new TimeOnly(14, 30)), Fresh).SendStart);
    }

    [Fact]
    public void A_crossing_at_59_9_s_still_fires()
    {
        var driver = new Driver(At(14, 29, 50));
        var show = Show(1, notes: new TimeOnly(14, 30));
        driver.Tick(show, Fresh);

        Assert.True(driver.Tick(show, Fresh, seconds: 69.65).SendStart);
    }

    [Fact]
    public void A_start_time_at_midnight_fires_across_the_day_wrap()
    {
        var driver = new Driver(At(23, 59, 59.25));
        var show = Show(1, notes: new TimeOnly(0, 0));

        // 23:59:59.5, then 00:00:00.5
        Assert.False(driver.Tick(show, Fresh).SendStart);
        Assert.True(driver.Tick(show, Fresh, seconds: 1).SendStart);
        Assert.DoesNotContain(driver.Log, line => line.Contains("already past", StringComparison.Ordinal));
    }

    [Fact]
    public void A_future_start_time_keeps_the_slide_rule_off()
    {
        var driver = new Driver(At(14, 0));
        var notes = new TimeOnly(14, 30);

        driver.Run(2, Show(1, notes: notes), Fresh);
        driver.Run(2, Show(2, notes: notes), Fresh);

        Assert.Equal(0, driver.Sends);
    }

    [Fact]
    public void The_tray_time_wins_over_the_notes_time()
    {
        var driver = new Driver(At(15, 59, 59));
        var show = Show(1, notes: new TimeOnly(14, 30));
        var tray = new TimeOnly(16, 0);

        driver.Tick(show, Fresh, tray);
        Assert.Contains("start time 16:00 from the tray", driver.Log);
        Assert.DoesNotContain(driver.Log, line => line.Contains("14:30", StringComparison.Ordinal));

        driver.Run(1.5, show, Fresh, tray);
        Assert.Equal(1, driver.Sends);
    }

    [Fact]
    public void A_tray_generation_change_clears_the_latch_in_the_tick_that_carries_the_value()
    {
        var driver = new Driver(At(15, 0));
        var show = Show(1);
        driver.Run(1, show, Running);
        driver.Run(1, show, Fresh);

        // The generation change and the new value arrive in the same tick
        driver.TrayGeneration++;
        var tray = new TimeOnly(15, 0);
        var result = driver.Tick(show, Fresh, tray);

        Assert.Contains("auto-start latch cleared from the tray", result.LogLines);
        Assert.True(result.SendStart);
    }

    [Fact]
    public void The_first_change_away_from_the_first_visible_slide_fires()
    {
        var driver = new Driver(At(10, 0));

        driver.Run(2, Show(2, first: 2), Fresh);
        Assert.Contains("no session start, the first slide change starts the clock", driver.Log);
        Assert.Equal(0, driver.Sends);

        Assert.True(driver.Tick(Show(3, first: 2), Fresh).SendStart);
        driver.Run(5, Show(3, first: 2), Fresh);
        Assert.DoesNotContain(NotFirstSlide, driver.Log);
    }

    [Fact]
    public void A_show_resumed_mid_deck_never_fires_on_a_slide_change()
    {
        var driver = new Driver(At(10, 0));

        driver.Run(2, Show(17), Fresh);
        driver.Run(2, Show(18), Fresh);
        driver.Run(2, Show(1), Fresh);
        driver.Run(2, Show(2), Fresh);

        Assert.Equal(0, driver.Sends);
        Assert.Single(
            driver.Log, line => line == NotFirstSlide);
    }

    [Fact]
    public void The_first_slide_of_a_new_show_is_not_a_change()
    {
        var driver = new Driver(At(10, 0));

        // Slide 1 to 2 would be a change within one show, but here a new show starts on slide 2
        driver.Run(2, Show(1, number: 1), Fresh);
        driver.Run(2, Show(2, number: 2), Fresh);

        Assert.Equal(0, driver.Sends);
    }

    [Fact]
    public void A_change_across_stale_data_does_not_count()
    {
        var driver = new Driver(At(10, 0));

        driver.Run(1, Show(1), Fresh);
        driver.Run(1, Show(1, stale: true), Fresh);
        driver.Run(1, Show(2), Fresh);
        driver.Run(1, new AutoStartShow(1, Key, null, 1, false, null), Fresh);
        driver.Run(1, Show(3), Fresh);

        Assert.Equal(0, driver.Sends);
    }

    [Fact]
    public void A_start_is_resent_each_second_until_the_clock_runs()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(1, Show(1), Fresh);

        var sends = new List<int>();
        for (var i = 0; i < 16; i++)
        {
            if (driver.Tick(Show(2), Fresh).SendStart)
            {
                sends.Add(i);
            }
        }

        Assert.Equal(new[] { 0, 4, 8, 12 }, sends);

        driver.Tick(Show(2), Running);
        driver.Run(20, Show(2), Running);
        Assert.Equal(4, driver.Sends);
        Assert.Single(driver.Log, line => line == "timer running after start sent (slide change)");
        Assert.DoesNotContain(driver.Log, line => line.Contains("did not start", StringComparison.Ordinal));
    }

    [Fact]
    public void A_window_that_ends_without_a_running_clock_is_logged()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(1, Show(1), Fresh);
        driver.Run(15, Show(2), Fresh);

        Assert.Equal(10, driver.Sends);
        Assert.Single(driver.Log, line => line == "start sent (slide change), timer did not start");

        driver.Run(30, Show(2), Fresh);
        Assert.Equal(10, driver.Sends);
    }

    public static TheoryData<TimerStatusLine?, string> NotEligible => new()
    {
        { null, "no timer connected" },
        { new TimerStatusLine(0, false, null), "timer firmware without auto-start" },
        { new TimerStatusLine(0, false, false), "clock already used" },
        { new TimerStatusLine(12, false, true), "clock already used" },
    };

    [Theory]
    [MemberData(nameof(NotEligible))]
    public void A_due_start_with_an_ineligible_timer_sends_nothing_and_logs_why(TimerStatusLine? status, string reason)
    {
        var driver = new Driver(At(14, 29, 59));
        var show = Show(1, notes: new TimeOnly(14, 30));

        driver.Run(15, show, status);

        Assert.Equal(0, driver.Sends);
        Assert.Single(driver.Log, line => line == $"start time 14:30 reached, clock not started by laptop: {reason}");
    }

    [Fact]
    public void A_timer_that_connects_within_the_window_still_gets_the_start()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(1, Show(1), null);
        driver.Run(3, Show(2), null);
        Assert.Contains("first slide change, clock not started by laptop: no timer connected", driver.Log);

        Assert.True(driver.Tick(Show(2), Fresh).SendStart);
    }

    [Fact]
    public void Demo_break_with_run_seen_then_power_cut_and_a_new_show_does_not_start()
    {
        // Review B1: talk running, Esc for a demo, power cut, board back with auto:true, Shift+F5
        var driver = new Driver(At(10, 0));
        driver.Run(2, Show(1, number: 1), Fresh);
        driver.Run(2, Show(4, number: 1), Running);
        Assert.Single(driver.Log, line => line == LatchSet);
        driver.Run(30, null, Running);
        driver.Run(30, null, null);
        driver.Run(30, null, Fresh);
        var sendsBefore = driver.Sends;

        driver.Run(2, Show(1, number: 2), Fresh);
        driver.Run(12, Show(2, number: 2), Fresh);

        Assert.Equal(sendsBefore, driver.Sends);
        Assert.Contains(LatchReason, driver.Log);
    }

    [Fact]
    public void The_latch_clears_after_30_min_without_a_show()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(2, Show(1, number: 1), Running);

        driver.Tick(null, Fresh);
        driver.Tick(null, Fresh, seconds: 1799);
        Assert.DoesNotContain("auto-start latch cleared after 30 min without a show", driver.Log);
        driver.Tick(null, Fresh, seconds: 1);
        Assert.Contains("auto-start latch cleared after 30 min without a show", driver.Log);

        driver.Run(1, Show(1, number: 2), Fresh);
        Assert.True(driver.Tick(Show(2, number: 2), Fresh).SendStart);
    }

    // #120: one latch for every presentation, so a renamed or another deck after a running clock
    // cannot look like a new talk
    [Fact]
    public void The_latch_covers_every_presentation()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(2, Show(1, number: 1, key: "a.pptx"), Running);

        driver.Run(1, Show(1, number: 2, key: "b.pptx"), Fresh);

        Assert.False(driver.Tick(Show(2, number: 2, key: "b.pptx"), Fresh).SendStart);
        Assert.Contains(LatchReason, driver.Log);
    }

    [Fact]
    public void After_30_min_without_a_show_another_presentation_can_start()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(2, Show(1, number: 1, key: "a.pptx"), Running);
        driver.Tick(null, Fresh);
        driver.Tick(null, Fresh, seconds: 1800);
        Assert.Contains("auto-start latch cleared after 30 min without a show", driver.Log);

        driver.Run(1, Show(1, number: 2, key: "b.pptx"), Fresh);

        Assert.True(driver.Tick(Show(2, number: 2, key: "b.pptx"), Fresh).SendStart);
    }

    [Fact]
    public void After_a_tray_change_another_presentation_can_start()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(2, Show(1, number: 1, key: "a.pptx"), Running);
        driver.Run(5, null, Fresh);

        // Set and Clear in the tray during the break: the Set clears the latch
        driver.TrayGeneration++;
        driver.Tick(null, Fresh, new TimeOnly(20, 0));
        driver.TrayGeneration++;
        driver.Tick(null, Fresh);
        Assert.Single(driver.Log, line => line == "auto-start latch cleared from the tray");

        driver.Run(1, Show(1, number: 2, key: "b.pptx"), Fresh);

        Assert.True(driver.Tick(Show(2, number: 2, key: "b.pptx"), Fresh).SendStart);
    }

    [Fact]
    public void The_kill_switch_never_sends()
    {
        var driver = new Driver(At(14, 29, 59), enabled: false);

        driver.Run(2, Show(1, notes: new TimeOnly(14, 30)), Fresh);
        driver.Run(2, Show(2, notes: new TimeOnly(14, 30)), Fresh);

        Assert.Equal(0, driver.Sends);
        Assert.Equal(new[] { "auto-start off (--no-auto-start)" }, driver.Log);
    }

    [Fact]
    public void A_tray_time_crossed_with_no_show_starts_nothing()
    {
        var driver = new Driver(At(14, 29, 59));

        driver.Run(120, null, Fresh, new TimeOnly(14, 30));

        Assert.Equal(0, driver.Sends);
    }

    [Fact]
    public void Every_change_of_the_auto_flag_is_logged_once()
    {
        var driver = new Driver(At(10, 0));

        driver.Run(2, null, Fresh);
        driver.Run(2, null, new TimerStatusLine(0, false, false));
        driver.Run(2, null, new TimerStatusLine(0, false, null));
        driver.Run(2, null, null);
        driver.Run(2, null, new TimerStatusLine(0, false, null));

        // The firmware line is logged once per connection
        Assert.Equal(
            new[] { "timer auto-start true", "timer auto-start false", Firmware, Firmware },
            driver.Log);
    }

    [Fact]
    public void Steady_states_log_nothing_after_the_first_tick()
    {
        var driver = new Driver(At(10, 0));

        driver.Run(100, null, Fresh);
        driver.Run(100, Show(1, notes: new TimeOnly(14, 30)), Fresh);
        driver.Run(100, Show(5, number: 2), Running);
        driver.Run(100, null, Running);

        Assert.Equal(
            new[]
            {
                "timer auto-start true",
                "session start 14:30 from the notes on slide 3",
                "timer auto-start false",
                LatchSet,
                "no session start, the first slide change starts the clock",
                NotFirstSlide,
            },
            driver.Log);
    }

    [Fact]
    public void Restored_time_on_the_title_slide_then_a_long_press_reset_fires_on_the_first_change()
    {
        // User decision B: a paused leftover time does not latch, only a running clock does
        var driver = new Driver(At(10, 0));
        driver.Run(2, Show(1), new TimerStatusLine(1200, false, false));
        driver.Run(2, Show(1), Fresh);

        Assert.True(driver.Tick(Show(2), Fresh).SendStart);
        Assert.DoesNotContain(LatchSet, driver.Log);
        Assert.DoesNotContain(NotFirstSlide, driver.Log);
    }

    [Fact]
    public void Paused_leftover_never_seen_running_then_power_cut_and_a_new_show_fires()
    {
        // Accepted consequence of decision B: the latch needs run=true. The bench run is to confirm
        // that run=true reaches the laptop before a cut (the latch line is in the laptop log)
        var driver = new Driver(At(10, 0));
        driver.Run(2, Show(1, number: 1), new TimerStatusLine(1200, false, false));
        driver.Run(2, Show(5, number: 1), new TimerStatusLine(1200, false, false));
        driver.Run(10, null, null);
        driver.Run(2, null, Fresh);
        driver.Run(1, Show(1, number: 2), Fresh);

        Assert.True(driver.Tick(Show(2, number: 2), Fresh).SendStart);
    }

    [Fact]
    public void A_change_swallowed_by_a_stale_gap_disarms_the_slide_rule()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(1, Show(1), Fresh);
        driver.Run(6, Show(1, stale: true), Fresh);
        driver.Run(60, Show(5), Fresh);
        driver.Run(1, Show(1), Fresh);
        driver.Run(1, Show(2), Fresh);

        Assert.Equal(0, driver.Sends);
        Assert.Single(driver.Log, line => line == NotFirstSlide);
    }

    [Fact]
    public void A_change_swallowed_by_a_lost_poll_disarms_the_slide_rule()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(1, Show(1), Fresh);
        driver.Tick(null, Fresh);
        driver.Run(60, Show(2), Fresh);
        driver.Run(1, Show(1), Fresh);
        driver.Run(1, Show(2), Fresh);

        Assert.Equal(0, driver.Sends);
    }

    [Fact]
    public void A_change_swallowed_by_an_unknown_slide_disarms_the_slide_rule()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(1, Show(1), Fresh);
        driver.Run(1, new AutoStartShow(1, Key, null, 1, false, null), Fresh);
        driver.Run(30, Show(3), Fresh);
        driver.Run(1, Show(1), Fresh);
        driver.Run(1, Show(2), Fresh);

        Assert.Equal(0, driver.Sends);
    }

    [Fact]
    public void A_stale_gap_while_still_on_the_first_slide_keeps_the_slide_rule()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(1, Show(1), Fresh);
        driver.Run(2, Show(1, stale: true), Fresh);
        driver.Run(1, Show(1), Fresh);

        Assert.True(driver.Tick(Show(2), Fresh).SendStart);
    }

    [Fact]
    public void A_slide_rule_switched_on_mid_show_after_leaving_the_first_slide_never_fires()
    {
        var driver = new Driver(At(14, 0));
        driver.Run(1, Show(1, notes: HalfPastTwo), Fresh);
        driver.Run(10, Show(9, notes: HalfPastTwo), Fresh);

        // The laptop slept past 14:30 while the show was on slide 9
        driver.Tick(Show(9, notes: HalfPastTwo), Fresh, wallSeconds: 1900);
        driver.Run(5, Show(9, notes: HalfPastTwo), Fresh);
        driver.Run(1, Show(1, notes: HalfPastTwo), Fresh);
        driver.Run(1, Show(2, notes: HalfPastTwo), Fresh);

        Assert.Equal(0, driver.Sends);
        Assert.Contains("start time 14:30 missed by a gap between two checks", driver.Log);
        Assert.Single(driver.Log, line => line == NotFirstSlide);
    }

    [Fact]
    public void An_ineligible_first_change_uses_up_the_slide_rule()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(1, Show(1), null);
        driver.Run(15, Show(2), null);
        driver.Run(1, Show(1), Fresh);
        driver.Run(1, Show(2), Fresh);

        Assert.Equal(0, driver.Sends);
    }

    [Fact]
    public void A_start_answered_while_no_show_is_followed_latches()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(1, Show(1, number: 1), Fresh);
        Assert.True(driver.Tick(Show(2, number: 1), Fresh).SendStart);

        // Esc right after the send, the clock runs, power cut, Shift+F5
        driver.Run(60, null, Running);
        driver.Run(5, null, null);
        driver.Run(5, null, Fresh);
        driver.Run(1, Show(1, number: 2), Fresh);
        driver.Run(2, Show(2, number: 2), Fresh);

        Assert.Equal(1, driver.Sends);
        Assert.Contains("timer running after start sent (slide change)", driver.Log);
        Assert.Contains(LatchSet, driver.Log);
        Assert.DoesNotContain(driver.Log, line => line.Contains("did not start", StringComparison.Ordinal));
        Assert.Contains(LatchReason, driver.Log);
    }

    [Fact]
    public void A_clock_tapped_during_a_demo_break_latches()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(1, Show(1, number: 1), Fresh);
        driver.Run(30, null, Running);
        driver.Run(5, null, null);
        driver.Run(5, null, Fresh);
        driver.Run(1, Show(1, number: 2), Fresh);
        driver.Run(2, Show(2, number: 2), Fresh);

        Assert.Equal(0, driver.Sends);
        Assert.Contains(LatchSet, driver.Log);
    }

    [Fact]
    public void A_long_demo_with_a_running_clock_keeps_the_latch()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(1, Show(1, number: 1), Running);
        driver.Run(1860, null, Running);
        driver.Run(5, null, Fresh);
        driver.Run(1, Show(1, number: 2), Fresh);
        driver.Run(1, Show(2, number: 2), Fresh);

        Assert.Equal(0, driver.Sends);
        Assert.DoesNotContain("auto-start latch cleared after 30 min without a show", driver.Log);
    }

    [Fact]
    public void A_start_time_with_no_timer_for_the_whole_window_falls_back_to_the_slide_rule()
    {
        var driver = new Driver(At(14, 29, 58));
        driver.Run(4, Show(1, notes: HalfPastTwo), null);
        driver.Run(10, Show(1, notes: HalfPastTwo), null);
        driver.Run(5, Show(1, notes: HalfPastTwo), Fresh);
        Assert.Equal(0, driver.Sends);
        Assert.Contains(
            "start time 14:30 reached with no timer connected, the first slide change starts the clock", driver.Log);

        Assert.True(driver.Tick(Show(2, notes: HalfPastTwo), Fresh).SendStart);
    }

    [Fact]
    public void A_start_time_that_finds_the_clock_used_does_not_fall_back()
    {
        var driver = new Driver(At(14, 29, 58));
        driver.Run(15, Show(1, notes: HalfPastTwo), new TimerStatusLine(0, false, false));
        driver.Run(2, Show(1, notes: HalfPastTwo), Fresh);
        driver.Run(2, Show(2, notes: HalfPastTwo), Fresh);

        Assert.Equal(0, driver.Sends);
    }

    [Fact]
    public void A_lost_poll_does_not_close_a_window_that_has_not_sent_yet()
    {
        var driver = new Driver(At(14, 29, 59.75));
        driver.Tick(Show(1, notes: HalfPastTwo), null, seconds: 0);
        driver.Run(1, Show(1, notes: HalfPastTwo), null);
        driver.Tick(null, null);
        driver.Run(0.75, Show(1, notes: HalfPastTwo), Fresh);

        Assert.Equal(1, driver.Sends);
    }

    // Bench finding: laptop start, long-press reset, tap; the next due event must not
    // credit the laptop for the tapped clock
    [Fact]
    public void A_clock_tapped_after_a_reset_is_not_credited_to_the_laptop()
    {
        var driver = new Driver(At(14, 29, 59));
        driver.Run(1.5, Show(1, notes: HalfPastTwo), Fresh);
        driver.Run(5, Show(1, notes: HalfPastTwo), Running);
        Assert.Contains("timer running after start sent (time)", driver.Log);

        // Pause, reset to 0 and a tap: the clock runs again, started by hand
        driver.Run(2, Show(1, notes: HalfPastTwo), new TimerStatusLine(6, false, false));
        driver.Run(2, Show(1, notes: HalfPastTwo), new TimerStatusLine(0, false, true));
        driver.Run(2, Show(1, notes: HalfPastTwo), Running);

        // A new show of the same deck, first slide change
        driver.Run(1, Show(1, number: 2, notes: null), Running);
        driver.Run(1, Show(2, number: 2, notes: null), Running);

        Assert.Equal(1, driver.Sends);
        Assert.DoesNotContain(driver.Log, line => line.EndsWith("clock already started by the laptop", StringComparison.Ordinal));
        Assert.Contains(driver.Log, line => line.StartsWith("first slide change, clock not started by laptop: ", StringComparison.Ordinal));
    }

    [Fact]
    public void A_tray_set_right_after_a_laptop_start_does_not_claim_the_clock_was_not_started()
    {
        var driver = new Driver(At(14, 29, 59));
        driver.Run(1.5, Show(1, notes: HalfPastTwo), Fresh);
        driver.Run(5, Show(1, notes: HalfPastTwo), Running);

        // The same time is set again in the tray
        driver.TrayGeneration++;
        driver.Run(2, Show(1, notes: HalfPastTwo), Running, HalfPastTwo);

        Assert.Equal(1, driver.Sends);
        Assert.Contains("start time 14:30 reached, clock already started by the laptop", driver.Log);
        Assert.DoesNotContain(driver.Log, line => line.Contains("not started", StringComparison.Ordinal));
    }

    [Fact]
    public void A_tray_clear_mid_show_on_a_later_slide_does_not_start_on_1_to_2()
    {
        var driver = new Driver(At(14, 29, 59));
        driver.Run(1.5, Show(1, notes: HalfPastTwo), Fresh, HalfPastTwo);
        driver.Run(5, Show(1, notes: HalfPastTwo), Running, HalfPastTwo);
        driver.Run(300, Show(7, notes: HalfPastTwo), Running, HalfPastTwo);

        // Power cut, then Clear in the tray: the latch goes, the notes time is long past
        driver.Run(5, Show(7, notes: HalfPastTwo), Fresh, HalfPastTwo);
        driver.TrayGeneration++;
        driver.Run(2, Show(7, notes: HalfPastTwo), Fresh);
        driver.Run(1, Show(1, notes: HalfPastTwo), Fresh);
        driver.Run(1, Show(2, notes: HalfPastTwo), Fresh);

        Assert.Equal(1, driver.Sends);
        Assert.Contains("auto-start latch cleared from the tray", driver.Log);
    }

    [Fact]
    public void A_new_show_right_after_a_send_neither_resends_at_once_nor_logs_a_failure()
    {
        var driver = new Driver(At(14, 29, 59.75));
        driver.Tick(Show(1, number: 1, notes: HalfPastTwo), Fresh, seconds: 0);
        Assert.True(driver.Tick(Show(1, number: 1, notes: HalfPastTwo), Fresh).SendStart);
        Assert.False(driver.Tick(Show(1, number: 2, notes: HalfPastTwo), Fresh).SendStart);
        driver.Run(2, Show(1, number: 2, notes: HalfPastTwo), Running);

        Assert.Equal(1, driver.Sends);
        Assert.Contains("timer running after start sent (time)", driver.Log);
        Assert.DoesNotContain(driver.Log, line => line.Contains("did not start", StringComparison.Ordinal));
    }

    [Fact]
    public void A_start_time_skipped_by_the_spring_forward_is_missed()
    {
        var driver = new Driver(At(1, 59, 59.5));
        var halfPastTwoAtNight = new TimeOnly(2, 30);
        driver.Tick(Show(1, notes: halfPastTwoAtNight), Fresh, seconds: 0);

        // 01:59:59.75 to 03:00:00: 02:30 never happens
        Assert.False(driver.Tick(Show(1, notes: halfPastTwoAtNight), Fresh, wallSeconds: 3600.25).SendStart);
        Assert.Contains(
            "start time 2:30 missed by a gap between two checks, the first slide change starts the clock", driver.Log);

        Assert.True(driver.Tick(Show(2, notes: halfPastTwoAtNight), Fresh).SendStart);
    }

    [Fact]
    public void A_backward_clock_step_before_the_start_time_still_fires_once_at_the_crossing()
    {
        var driver = new Driver(At(14, 29, 59));
        driver.Tick(Show(1, notes: HalfPastTwo), Fresh, seconds: 0);
        driver.Tick(Show(1, notes: HalfPastTwo), Fresh, wallSeconds: -59);
        Assert.Equal(0, driver.Sends);

        driver.Run(72, Show(1, notes: HalfPastTwo), Fresh);

        // Sent at the crossing, then resent each second of the 10 s window: one due event
        Assert.Single(driver.Log, line => line == "start sent (time), timer did not start");
        Assert.Equal(10, driver.Sends);
    }

    [Fact]
    public void A_backward_clock_step_after_the_start_does_not_fire_again()
    {
        // The board never runs, so no latch is involved: only the time rule is tested
        var driver = new Driver(At(14, 29, 59));
        driver.Run(12, Show(1, notes: HalfPastTwo), Fresh);
        Assert.Equal(10, driver.Sends);

        // 14:30:11 back to 14:29:56, then forward across 14:30 again
        driver.Tick(Show(1, notes: HalfPastTwo), Fresh, wallSeconds: -15);
        driver.Run(20, Show(1, notes: HalfPastTwo), Fresh);

        Assert.Equal(10, driver.Sends);
        Assert.Single(driver.Log, line => line == "start sent (time), timer did not start");
    }

    [Theory]
    [InlineData(30, true)]
    [InlineData(70, false)]
    public void A_lost_show_across_the_start_time_fires_only_within_60_s(double gapSeconds, bool fires)
    {
        var driver = new Driver(At(14, 29, 50));
        driver.Tick(Show(1, notes: HalfPastTwo), Fresh, seconds: 0);
        driver.Run(gapSeconds, null, Fresh);

        Assert.Equal(fires, driver.Tick(Show(1, notes: HalfPastTwo), Fresh).SendStart);
        if (!fires)
        {
            Assert.Contains(
                "start time 14:30 missed by a gap between two checks, the first slide change starts the clock", driver.Log);
            Assert.True(driver.Tick(Show(2, notes: HalfPastTwo), Fresh).SendStart);
        }
    }

    [Fact]
    public void A_renamed_presentation_within_the_same_show_keeps_the_latch()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(1, Show(1, key: "Presentation1"), Fresh);
        driver.Run(1, Show(1, key: "Presentation1"), Running);

        // Save As during the show, then a power cut
        driver.Run(1, Show(1, key: "talk.pptx"), Fresh);
        driver.Run(1, Show(2, key: "talk.pptx"), Fresh);

        Assert.Equal(0, driver.Sends);
        Assert.Contains(LatchReason, driver.Log);
    }

    [Fact]
    public void A_start_due_on_stale_data_is_logged()
    {
        var driver = new Driver(At(14, 30, 10));

        Assert.True(driver.Tick(Show(1, notes: HalfPastTwo, stale: true), Fresh).SendStart);
        Assert.Contains("start due while PowerPoint data was stale", driver.Log);
    }

    [Fact]
    public void A_tray_clear_with_no_tray_value_keeps_the_latch()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(1, Show(1, number: 1), Fresh);
        driver.Run(2, Show(4, number: 1), Running);
        driver.Run(5, null, Running);
        driver.Run(5, null, null);
        driver.Run(5, null, Fresh);

        // Clear in the tray while no tray value is set
        driver.TrayGeneration++;
        driver.Run(1, null, Fresh);
        driver.Run(1, Show(1, number: 2), Fresh);
        driver.Run(1, Show(2, number: 2), Fresh);

        Assert.Equal(0, driver.Sends);
        Assert.DoesNotContain("auto-start latch cleared from the tray", driver.Log);
        Assert.Contains(LatchReason, driver.Log);
    }

    [Fact]
    public void A_rename_across_a_new_show_during_a_break_keeps_the_latch_120_N2()
    {
        // Formerly the accepted residual N2: a first save during a break, F5 from slide 1 and a
        // power cut. Closed by #120: the latch covers every presentation
        var driver = new Driver(At(10, 0));
        driver.Run(1, Show(1, number: 1, key: "Presentation1"), Running);
        driver.Run(5, null, Running);
        driver.Run(5, null, null);
        driver.Run(5, null, Fresh);
        driver.Run(1, Show(1, number: 2, key: "C:/talk.pptx"), Fresh);

        Assert.False(driver.Tick(Show(2, number: 2, key: "C:/talk.pptx"), Fresh).SendStart);
        Assert.Contains(LatchReason, driver.Log);
    }

    // A Set and a Clear between two ticks leave no tray value before or after, but are a change
    [Fact]
    public void A_tray_set_and_clear_between_two_ticks_clears_the_latch()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(2, Show(1, number: 1, key: "a.pptx"), Running);
        driver.Run(5, null, Fresh);

        driver.TrayGeneration += 2;
        driver.Tick(null, Fresh);
        Assert.Contains("auto-start latch cleared from the tray", driver.Log);

        driver.Run(1, Show(1, number: 2, key: "b.pptx"), Fresh);
        Assert.True(driver.Tick(Show(2, number: 2, key: "b.pptx"), Fresh).SendStart);
    }

    [Fact]
    public void A_send_names_its_trigger_and_window()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(1, Show(1), Fresh);

        var first = driver.Tick(Show(2), Fresh);
        driver.Run(0.75, Show(2), Fresh);
        var resend = driver.Tick(Show(2), Fresh);

        Assert.True(first.SendStart);
        Assert.Equal("slide change", first.Trigger);
        Assert.True(resend.SendStart);
        Assert.Equal(first.Window, resend.Window);
        Assert.NotEqual(0, first.Window);
    }

    private const string EndedRunning = "slide show ended, clock still running from the laptop start";

    [Fact]
    public void A_show_ending_while_the_laptop_started_clock_runs_untouched_is_logged_once()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(1, Show(1), Fresh);
        driver.Run(1, Show(2), Fresh);
        driver.Run(2, Show(2), Running);

        driver.Run(2, null, Running);

        Assert.Single(driver.Log, line => line == EndedRunning);
    }

    [Fact]
    public void A_show_ending_after_a_pause_since_the_laptop_start_is_not_logged()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(1, Show(1), Fresh);
        driver.Run(1, Show(2), Fresh);
        driver.Run(1, Show(2), Running);
        driver.Run(1, Show(2), new TimerStatusLine(3, false, false));
        driver.Run(1, Show(2), Running);

        driver.Run(1, null, Running);

        Assert.DoesNotContain(EndedRunning, driver.Log);
    }

    [Fact]
    public void A_show_ending_with_a_tapped_clock_is_not_logged()
    {
        var driver = new Driver(At(10, 0));
        driver.Run(2, Show(4), Running);

        driver.Run(1, null, Running);

        Assert.DoesNotContain(EndedRunning, driver.Log);
    }
}
