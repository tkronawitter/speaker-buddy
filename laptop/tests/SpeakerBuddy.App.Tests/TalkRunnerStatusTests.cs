using SpeakerBuddy.Core;

namespace SpeakerBuddy.App.Tests;

// The status the talk thread hands to the tray, through the real trigger and controller; the fake
// PowerPoint returns _poll and the fake link stands for the timer
public class TalkRunnerStatusTests
{
    private static readonly DateTime Start = new(2026, 1, 1, 14, 0, 0, DateTimeKind.Local);
    private static readonly TimerStatusLine Untouched = new(0, false, true);
    private static readonly TimerStatusLine ClockRuns = new(5, true, false);

    private readonly MemoryLog _log = new();
    private readonly FakeTimerLink _link = new();
    private PollResult _poll = new(true, null);
    private TimeSpan _now;

    private TalkRunner Runner(bool autoStart = true) =>
        new(600, _log.Write, poll: () => _poll, link: _link, clock: () => _now, autoStart: autoStart);

    private static ShowState Deck(int slide, int number = 1, string? start = null) =>
        new("talk.pptx", slide,
            [new SlideNotes(1, false, start is null ? null : $"## session start {start}"), new SlideNotes(2, false, "## 1:00"),
             new SlideNotes(3, false, "## 0:30")], number);

    // One poll and one tick a second later
    private void Next(TalkRunner runner, TimerStatusLine? status = null)
    {
        if (status is not null)
        {
            _link.RaiseStatus(status);
        }

        runner.PollOnce();
        Tick(runner);
    }

    // A tick without a poll: the one before hangs
    private void Tick(TalkRunner runner, double seconds = 1)
    {
        runner.Tick(_now, Start + _now);
        _now += TimeSpan.FromSeconds(seconds);
    }

    private static string ShowText(TalkRunner runner) => StatusText.Show(runner.Status!, runner.Port is not null);

    private static string? StartText(TalkRunner runner) =>
        StatusText.Start(runner.Status!, runner.Port is not null, runner.LostTimer);

    [Fact]
    public void There_is_no_status_before_the_first_tick()
    {
        using var runner = Runner();
        Assert.Null(runner.Status);

        Next(runner);

        Assert.Equal("waiting for the slide show", ShowText(runner));
    }

    // The deck has a mark of 0:30 after one of 1:00: the log ignores it, and so does the count
    [Fact]
    public void The_marks_are_counted_as_in_the_log()
    {
        using var runner = Runner();
        _poll = new(true, Deck(1));

        Next(runner, Untouched);

        Assert.Equal("following the slide show, 1 time mark", ShowText(runner));
        Assert.Contains("1 marks, highest 60 s", _log.Lines);
    }

    [Fact]
    public void A_timer_never_seen_is_not_a_lost_one()
    {
        using var runner = Runner();
        Assert.False(runner.LostTimer);
        _link.RaiseConnected("COM7");
        Assert.False(runner.LostTimer);

        _link.RaiseDisconnected();

        Assert.True(runner.LostTimer);
        Assert.Null(runner.Port);
    }

    [Fact]
    public void Stale_data_of_a_followed_show_turns_the_colours_off_until_an_answer()
    {
        using var runner = Runner();
        _poll = new(true, Deck(1));
        Next(runner, Untouched);

        for (var i = 0; i < 5; i++)
        {
            Tick(runner);
        }

        Assert.Equal(ShowPhase.Following, runner.Status!.Show);
        Tick(runner);
        Assert.Equal("colours off until PowerPoint answers", ShowText(runner));

        Next(runner);
        Assert.Equal(ShowPhase.Following, runner.Status!.Show);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Without_a_show_a_silent_powerpoint_is_reported_also_if_it_never_answered(bool answeredOnce)
    {
        using var runner = Runner();
        if (answeredOnce)
        {
            runner.PollOnce();
        }

        for (var i = 0; i <= 5; i++)
        {
            Tick(runner);
        }

        Assert.Equal(ShowPhase.Waiting, runner.Status!.Show);
        Tick(runner);
        Assert.Equal("PowerPoint not responding, check for an open dialog", ShowText(runner));

        Next(runner);
        Assert.Equal(ShowPhase.Waiting, runner.Status!.Show);
    }

    [Fact]
    public void A_timer_back_at_0_mid_talk_keeps_the_colours_off_until_the_show_ends()
    {
        using var runner = Runner();
        _link.RaiseConnected("COM7");
        _poll = new(true, Deck(2));
        Next(runner, new TimerStatusLine(90, true, false));

        _link.RaiseDisconnected();
        _link.RaiseConnected("COM7");
        Next(runner, Untouched);

        Assert.Equal("following the slide show, colours off until it ends", ShowText(runner));
        Assert.Equal("tap the timer to start the clock", StartText(runner));

        // Stale on top: an answer from PowerPoint would not bring the colours back
        for (var i = 0; i < 7; i++)
        {
            Tick(runner);
        }

        Assert.Contains(_log.Lines, line => line.StartsWith("PowerPoint data stale since", StringComparison.Ordinal));
        Assert.Equal(ShowPhase.TimeLost, runner.Status!.Show);

        _poll = new(true, null);
        Next(runner);
        Assert.Equal(ShowPhase.Waiting, runner.Status!.Show);
    }

    [Fact]
    public void A_restored_clock_that_is_reset_is_no_longer_paused()
    {
        using var runner = Runner();
        _link.RaiseConnected("COM7");
        _poll = new(true, Deck(2));
        Next(runner, new TimerStatusLine(90, true, false));
        _link.RaiseDisconnected();
        _link.RaiseConnected("COM7");
        Next(runner, new TimerStatusLine(90, false, false));
        Assert.Equal(ShowPhase.Paused, runner.Status!.Show);

        Next(runner, Untouched);

        Assert.Equal("following the slide show, 1 time mark", ShowText(runner));
    }

    [Fact]
    public void A_clock_restored_paused_asks_for_the_tap_until_it_runs()
    {
        using var runner = Runner();
        _link.RaiseConnected("COM7");
        _poll = new(true, Deck(2));
        Next(runner, new TimerStatusLine(90, true, false));

        _link.RaiseDisconnected();
        _link.RaiseConnected("COM7");
        Next(runner, new TimerStatusLine(90, false, false));
        Assert.Equal("paused after the reconnect, tap the timer to go on", ShowText(runner));

        Next(runner, new TimerStatusLine(91, true, false));
        Assert.Equal(ShowPhase.Following, runner.Status!.Show);
    }

    // The clock ran in the show and was reset: the laptop will not start it again, with or without a
    // start time, in this show, after it and in the next one
    [Theory]
    [InlineData(null)]
    [InlineData("14:30")]
    public void After_a_used_clock_no_start_is_promised(string? start)
    {
        using var runner = Runner();
        _link.RaiseConnected("COM7");
        _poll = new(true, Deck(1, 1, start));
        Next(runner, Untouched);
        Assert.StartsWith("clock starts at", StartText(runner), StringComparison.Ordinal);

        Next(runner, ClockRuns);
        Next(runner, Untouched);
        Assert.Equal("tap the timer to start the clock", StartText(runner));

        _poll = new(true, null);
        Next(runner);
        Assert.Equal("tap the timer to start the clock", StartText(runner));

        _poll = new(true, Deck(1, 2, start));
        Next(runner);
        Assert.Equal("tap the timer to start the clock", StartText(runner));
    }

    [Fact]
    public void A_show_past_its_first_slide_promises_no_slide_change_but_a_later_start_time()
    {
        using var runner = Runner();
        _link.RaiseConnected("COM7");
        _poll = new(true, Deck(2));
        Next(runner, Untouched);
        Assert.Equal("tap the timer to start the clock", StartText(runner));

        runner.SetStartTime(new TimeOnly(14, 30));
        Next(runner);
        Assert.Equal("clock starts at 14:30 (menu)", StartText(runner));
    }

    // The trigger sent for 10 s and the timer never started: that start time is used up
    [Fact]
    public void A_start_time_sent_in_vain_ends_in_the_tap()
    {
        using var runner = Runner();
        _link.RaiseConnected("COM7");
        _poll = new(true, Deck(1, 1, "14:00"));
        Next(runner, Untouched);
        Assert.Contains(_link.Sent, line => line is StartLine);
        Assert.Equal("clock starts at 14:00 (notes)", StartText(runner));

        for (var i = 0; i < 11; i++)
        {
            Next(runner);
        }

        Assert.Equal("tap the timer to start the clock", StartText(runner));
    }

    // Decision 2 of #72: with no timer in the whole window the time counts as missed, before the 60 s
    [Fact]
    public void A_start_time_the_trigger_holds_as_missed_has_passed()
    {
        using var runner = Runner();
        _poll = new(true, Deck(1, 1, "14:00"));
        for (var i = 0; i < 12; i++)
        {
            Next(runner);
        }

        Assert.Equal("14:00 passed, first slide change starts it", StartText(runner));

        // The one slide change is gone too, and without a timer no tap is advised
        _poll = new(true, Deck(2, 1, "14:00"));
        for (var i = 0; i < 12; i++)
        {
            Next(runner);
        }

        Assert.Null(StartText(runner));
        Assert.Equal(StartHint.TapTimer, StatusText.Hint(runner.Status!, false));
    }

    [Fact]
    public void Before_the_show_the_open_decks_start_time_counts()
    {
        using var runner = Runner();
        _poll = new(true, null, new SessionStart(1, new TimeOnly(14, 30)));
        Next(runner);
        Assert.Equal("clock starts at 14:30 (notes)", StartText(runner));

        _poll = new(true, null, new SessionStart(1, new TimeOnly(13, 30)));
        Next(runner);
        Assert.Equal("13:30 passed, first slide change starts it", StartText(runner));
    }

    [Fact]
    public void Auto_start_off_reaches_the_status()
    {
        using var runner = Runner(autoStart: false);

        _link.RaiseConnected("COM7");
        Next(runner, Untouched);

        Assert.Equal("auto-start off, tap the timer to start", StartText(runner));
    }

    [Fact]
    public void A_failed_tick_keeps_the_status_of_the_one_before()
    {
        using var runner = Runner();
        Next(runner);
        var before = runner.Status;

        _link.WhileSending = _ => throw new InvalidOperationException("port gone");
        Next(runner);
        Assert.Same(before, runner.Status);

        _link.WhileSending = null;
        Next(runner);
        Assert.NotSame(before, runner.Status);
    }
}
