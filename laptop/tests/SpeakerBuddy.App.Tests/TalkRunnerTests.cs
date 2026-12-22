using SpeakerBuddy.Core;

namespace SpeakerBuddy.App.Tests;

public class TalkRunnerTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 9, 0, 0, DateTimeKind.Utc);
    private static readonly StateLine Neutral = new(ColorScheme.Default.Neutral, null);

    private static readonly ShowState Show = new(@"C:\talks\talk.pptx", 1,
        [new SlideNotes(1, false, null), new SlideNotes(2, false, null)], 1);

    private readonly MemoryLog _log = new();
    private readonly FakeTimerLink _link = new();
    private readonly Queue<Func<PollResult>> _polls = new();

    // The runner's monotonic clock as the poll thread sees it; Step moves it with the tick time
    private long _clockTicks;

    private TimeSpan ClockNow
    {
        get => TimeSpan.FromTicks(Interlocked.Read(ref _clockTicks));
        set => Interlocked.Exchange(ref _clockTicks, value.Ticks);
    }

    // The fake PowerPoint source: each tick takes the next queued poll, the last one repeats
    private PollResult Poll()
    {
        var next = _polls.Count > 1 ? _polls.Dequeue() : _polls.Peek();
        return next();
    }

    private TalkRunner Runner(int? length = 600, params Func<PollResult>[] polls)
    {
        foreach (var poll in polls.Length == 0 ? [NoShow] : polls)
        {
            _polls.Enqueue(poll);
        }

        return new TalkRunner(length, _log.Write, poll: Poll, link: _link, clock: () => ClockNow);
    }

    // The poll thread's poll followed by the talk thread's tick, in one deterministic step; the
    // monotonic clock runs from T0 and the wall clock follows it
    private void Step(TalkRunner runner, DateTime now)
    {
        ClockNow = now - T0;
        runner.PollOnce();
        runner.Tick(now - T0, now.ToLocalTime());
    }

    // Slide 2 carries a mark at 1:00, so t=60 on slide 2 is on plan: green
    private static readonly ShowState OnMark = new(@"C:\talks\talk.pptx", 2,
        [new SlideNotes(1, false, null), new SlideNotes(2, false, "## 1:00")], 1);

    private static readonly StateLine Green = new(ColorScheme.Default.Green, null);

    private static PollResult AtMark() => new(true, OnMark);

    private StateLine LastState() => _link.Sent.OfType<StateLine>().Last();

    // A reset followed by a tap within one 250 ms tick: the tick only sees {0, run:true}, but the
    // evaluation must start over all the same (#74)
    [Fact]
    public void A_reset_hidden_by_a_quick_tap_still_starts_the_evaluation_over()
    {
        var atFive = new ShowState(@"C:\talks\talk.pptx", 2,
            [new SlideNotes(1, false, null), new SlideNotes(2, false, "## 5:00")], 1);
        using var runner = Runner(600, () => new PollResult(true, atFive));
        _link.RaiseStatus(new TimerStatusLine(300, true));
        Step(runner, T0);
        Assert.Equal(Green, LastState());

        // Long press, then a tap at once: both statuses arrive between two ticks
        _link.RaiseStatus(new TimerStatusLine(0, false));
        _link.RaiseStatus(new TimerStatusLine(0, true));
        Step(runner, T0.AddSeconds(1));

        // Started over at 0 on the slide of the 5:00 mark: far ahead, red
        Assert.Equal(ColorScheme.Default.Red, LastState().Color);
    }

    // After a reconnect the first {0, run:false} latches a reset (no previous status) and is the
    // power-loss sign at once; the time-loss guard must win (review of #74, L5)
    [Fact]
    public void A_timer_back_at_0_after_a_disconnect_mid_talk_stays_neutral_despite_the_latched_reset()
    {
        var atFive = new ShowState(@"C:\talks\talk.pptx", 2,
            [new SlideNotes(1, false, null), new SlideNotes(2, false, "## 5:00")], 1);
        using var runner = Runner(600, () => new PollResult(true, atFive));
        _link.RaiseStatus(new TimerStatusLine(300, true));
        Step(runner, T0);
        Assert.Equal(Green, LastState());

        _link.RaiseDisconnected();
        _link.RaiseConnected("COM7");
        _link.RaiseStatus(new TimerStatusLine(0, false));
        Step(runner, T0.AddSeconds(1));
        _link.RaiseStatus(new TimerStatusLine(3, true));
        Step(runner, T0.AddSeconds(2));

        Assert.Equal(Neutral, LastState());
        Assert.Contains("timer came back at 0 after a disconnect at t=300 s, colours off until the show ends", _log.Lines);
    }

    // A PowerPoint that answers with errors for more than 5 s must not leave a colour drifting on
    // old slide data; the show stays followed and the colours return with the data (#74)
    [Fact]
    public void Stale_powerpoint_data_turns_the_timer_neutral_until_it_is_fresh_again()
    {
        using var runner = Runner(600, AtMark, Busy, Busy, Busy, Busy, Busy, Busy, AtMark);
        _link.RaiseStatus(new TimerStatusLine(60, true));

        Step(runner, T0);
        Assert.Equal(Green, LastState());
        for (var s = 1; s <= 5; s++)
        {
            Step(runner, T0.AddSeconds(s));
        }

        Assert.Equal(Green, LastState());

        Step(runner, T0.AddSeconds(6));
        Assert.Equal(Neutral, LastState());
        Assert.DoesNotContain(_link.Sent, line => line is EndedLine);
        Assert.Single(_log.Lines, line => line.StartsWith("PowerPoint data stale since ", StringComparison.Ordinal));

        Step(runner, T0.AddSeconds(7));
        Assert.Equal(Green, LastState());
        Assert.Contains("PowerPoint data back after 7 s, colours on again", _log.Lines);
    }

    // A poll stuck inside one COM call never turns Ok false; its age decides (#74)
    [Fact]
    public void A_hanging_powerpoint_call_is_logged_and_turns_the_timer_neutral()
    {
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        using var runner = Runner(600, AtMark, () =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            return AtMark();
        });
        _link.RaiseStatus(new TimerStatusLine(60, true));
        Step(runner, T0);

        ClockNow = TimeSpan.FromSeconds(1);
        var poll = new Thread(runner.PollOnce) { IsBackground = true };
        poll.Start();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)), "poll did not start");

        runner.Tick(TimeSpan.FromSeconds(6.5), T0.AddSeconds(6.5).ToLocalTime());
        runner.Tick(TimeSpan.FromSeconds(7), T0.AddSeconds(7).ToLocalTime());

        Assert.Equal(Neutral, LastState());
        Assert.Single(_log.Lines, line => line.StartsWith("PowerPoint call hanging for 5 s", StringComparison.Ordinal));

        release.Set();
        Assert.True(poll.Join(TimeSpan.FromSeconds(5)), "poll did not end");
    }

    [Fact]
    public void A_wall_clock_step_back_does_not_hold_back_the_keepalive()
    {
        using var runner = Runner();
        var wall = T0.ToLocalTime();

        runner.PollOnce();
        runner.Tick(TimeSpan.Zero, wall);
        // Time sync moves the wall clock back by an hour; the monotonic clock keeps going
        runner.Tick(TimeSpan.FromSeconds(1), wall.AddHours(-1));
        runner.Tick(TimeSpan.FromSeconds(2), wall.AddHours(-1).AddSeconds(1));

        Assert.Equal([Neutral, Neutral, Neutral], _link.Sent);
    }

    // A transient write failure must not lose L, or the talk runs without overtime (#74)
    [Fact]
    public void A_failed_length_line_is_sent_again_until_it_goes_out()
    {
        using var runner = Runner(null, Running);
        var failures = 2;
        _link.Fails = line => line is LengthLine && failures-- > 0;

        Step(runner, T0);
        Step(runner, T0.AddMilliseconds(250));
        Step(runner, T0.AddMilliseconds(500));
        Step(runner, T0.AddMilliseconds(750));

        // Show has no marks, so L is unknown: one L:null got through on the third try, never again
        Assert.Equal(-1, failures);
        Assert.Single(_link.Sent, line => line is LengthLine);
        Assert.Contains(new LengthLine(null), _link.Sent);
    }

    [Fact]
    public void A_length_line_that_failed_while_disconnected_goes_out_with_the_connect()
    {
        using var runner = Runner(600, Running);
        _link.Fails = _ => true;
        Step(runner, T0);

        _link.Fails = null;
        _link.RaiseConnected("COM7");
        Step(runner, T0.AddMilliseconds(250));

        Assert.Equal([new LengthLine(600)], _link.Sent.OfType<LengthLine>());
    }

    [Fact]
    public void The_first_tick_sends_at_once()
    {
        using var runner = Runner();

        runner.PollOnce();
        runner.Tick(TimeSpan.Zero, T0.ToLocalTime());

        Assert.Equal([Neutral], _link.Sent);
    }

    private static PollResult NoShow() => new(true, null);

    private static PollResult Running() => new(true, Show);

    private static PollResult Busy() => new(false, null);

    [Fact]
    public void Connected_sends_the_length_and_shows_the_port()
    {
        using var runner = Runner(600);

        _link.RaiseConnected("COM7");

        Assert.Equal("COM7", runner.Port);
        Assert.Equal([new LengthLine(600)], _link.Sent);
        Assert.Contains("timer connected on COM7", _log.Lines);
    }

    // A connect during a tick's write must not overtake the tick: the replay goes out after the
    // tick's lines, never between or before them (#73)
    [Fact]
    public void A_connect_during_a_tick_sends_its_replay_after_the_tick()
    {
        using var runner = Runner(600, Running);
        _link.RaiseStatus(new TimerStatusLine(30, true));
        Thread? connect = null;
        _link.WhileSending = _ =>
        {
            if (connect is not null)
            {
                return;
            }

            _link.WhileSending = null;
            connect = new Thread(() => _link.RaiseConnected("COM7"));
            connect.Start();

            // Without the send lock the replay completes in this window and lands first
            connect.Join(TimeSpan.FromMilliseconds(300));
        };

        Step(runner, T0);
        Assert.True(connect!.Join(TimeSpan.FromSeconds(5)), "connect replay did not finish");

        var tickThread = Environment.CurrentManagedThreadId;
        var senders = _link.SentBy;
        Assert.Contains(senders, id => id != tickThread);
        var firstReplay = senders.ToList().FindIndex(id => id != tickThread);
        Assert.True(firstReplay > 0, "the replay overtook the tick");
        Assert.All(senders.Skip(firstReplay), id => Assert.NotEqual(tickThread, id));
        Assert.Equal(new LengthLine(600), _link.Sent[firstReplay]);
    }

    [Fact]
    public void Without_a_show_a_neutral_state_goes_out_once_per_second()
    {
        using var runner = Runner();

        Step(runner, T0);
        Step(runner, T0.AddMilliseconds(250));
        Step(runner, T0.AddMilliseconds(999));
        Step(runner, T0.AddSeconds(1));

        Assert.Equal([Neutral, Neutral], _link.Sent);
    }

    [Fact]
    public void A_busy_powerpoint_keeps_the_last_show_instead_of_ending_it()
    {
        using var runner = Runner(600, Running, Busy);

        Step(runner, T0);
        Step(runner, T0.AddSeconds(1));
        Step(runner, T0.AddSeconds(2));

        Assert.DoesNotContain(_link.Sent, line => line is EndedLine);
        Assert.Equal(3, _link.Sent.Count(line => line is StateLine));
    }

    [Fact]
    public void The_end_of_the_show_sends_the_ended_line()
    {
        using var runner = Runner(600, Running, NoShow);

        Step(runner, T0);
        Step(runner, T0.AddMilliseconds(250));

        Assert.Single(_link.Sent, line => line is EndedLine);
    }

    [Fact]
    public void A_status_from_the_timer_reaches_the_evaluation()
    {
        using var runner = Runner(600, Running);

        _link.RaiseStatus(new TimerStatusLine(30, true));
        Step(runner, T0);

        Assert.Contains(_log.Lines, line => line.StartsWith("t=30 ", StringComparison.Ordinal));
        Assert.IsType<StateLine>(_link.Sent[^1]);
    }

    [Fact]
    public void With_a_rehearsal_log_each_slide_change_is_written()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"speaker-buddy-tests-{Guid.NewGuid():N}");
        try
        {
            _polls.Enqueue(Running);
            _polls.Enqueue(Running);
            _polls.Enqueue(() => new PollResult(true, Show with { SlideIndex = 2 }));
            var rehearsal = new RehearsalLog(folder, _log.Write);
            using var runner = new TalkRunner(600, _log.Write, poll: Poll, link: _link, rehearsal: rehearsal);

            _link.RaiseStatus(new TimerStatusLine(30, true));
            Step(runner, T0);
            Step(runner, T0.AddSeconds(1));
            _link.RaiseStatus(new TimerStatusLine(95, true));
            Step(runner, T0.AddSeconds(2));

            var time = T0.ToLocalTime();
            Assert.Equal(
            [
                RehearsalRow.Header,
                $"{time:HH:mm:ss},1,,30,,neutral",
                $"{time.AddSeconds(2):HH:mm:ss},2,,95,,neutral",
            ],
            File.ReadAllLines(rehearsal.CurrentFile!));
            Assert.Contains($"rehearsal log: {rehearsal.CurrentFile}", _log.Lines);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [Fact]
    public void Without_a_rehearsal_log_nothing_is_written()
    {
        using var runner = Runner(600, Running);

        _link.RaiseStatus(new TimerStatusLine(30, true));
        Step(runner, T0);

        Assert.DoesNotContain(_log.Lines, line => line.StartsWith("rehearsal", StringComparison.Ordinal));
    }

    [Fact]
    public void A_throwing_poll_is_logged_and_the_ticks_still_send()
    {
        using var runner = Runner(600, () => throw new InvalidOperationException("COM gone"), NoShow);

        Step(runner, T0);
        Step(runner, T0.AddSeconds(1));

        Assert.Contains("poll failed and was skipped: InvalidOperationException COM gone", _log.Lines);
        Assert.Equal([Neutral, Neutral], _link.Sent);
    }

    [Fact]
    public void A_poll_hanging_in_powerpoint_does_not_stop_the_line_every_second()
    {
        // PowerPoint closing: the COM call blocks for 5 s, the timer drops offline after 3 s
        using var hang = new ManualResetEventSlim();
        using var runner = new TalkRunner(600, _log.Write, poll: () =>
        {
            hang.Wait(TimeSpan.FromSeconds(5));
            return NoShow();
        }, link: _link);

        runner.Start();
        Thread.Sleep(TimeSpan.FromSeconds(3.5));
        var sent = _link.Sent.Count(line => line is StateLine);
        hang.Set();

        Assert.InRange(sent, 3, 5);
    }

    [Fact]
    public void A_poll_stuck_in_powerpoint_does_not_hold_up_stop()
    {
        using var hang = new ManualResetEventSlim();
        var runner = new TalkRunner(600, _log.Write, poll: () =>
        {
            hang.Wait();
            return NoShow();
        }, link: _link);
        runner.Start();
        Wait.Until(() => _link.Sent.Count > 0, "the first tick of the talk thread");

        var watch = System.Diagnostics.Stopwatch.StartNew();
        runner.Dispose();
        watch.Stop();
        hang.Set();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"stop took {watch.Elapsed}");
        Assert.Equal(1, _link.DisposeCount);
        // Released, the stuck poll may still log after the stop line
        Assert.Contains("stopped, port released, PowerPoint poll did not end in time", _log.Lines);
    }

    // A fake poll that takes the given time on the injected monotonic clock
    private Func<PollResult> Taking(double ms, Func<PollResult> poll) => () =>
    {
        ClockNow += TimeSpan.FromMilliseconds(ms);
        return poll();
    };

    [Theory]
    [InlineData(999, null)]
    [InlineData(1500, "PowerPoint poll slow: 1-2 s")]
    [InlineData(3000, "PowerPoint poll slow: 2-5 s")]
    [InlineData(4999, "PowerPoint poll slow: 2-5 s")]
    // From 5 s on the talk thread's "call hanging" line covers it
    [InlineData(5000, null)]
    public void A_slow_poll_is_logged_with_its_range(double ms, string? expected)
    {
        using var runner = Runner(600, Taking(ms, NoShow));

        runner.PollOnce();

        var slow = _log.Lines.Where(line => line.StartsWith("PowerPoint poll slow", StringComparison.Ordinal));
        Assert.Equal(expected is null ? [] : [expected], slow);
    }

    [Fact]
    public void A_run_of_slow_polls_folds_into_one_line_with_a_count_in_the_log_file()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"speaker-buddy-tests-{Guid.NewGuid():N}");
        var day = new DateTime(2026, 12, 10, 21, 0, 0);
        var file = new FileLog(folder, () => day);
        try
        {
            using (var runner = new TalkRunner(600, file.Write, poll: Taking(1200, NoShow), link: _link, clock: () => ClockNow))
            {
                runner.PollOnce();
                runner.PollOnce();
                runner.PollOnce();
                file.Write("next line");
            }

            var lines = File.ReadAllLines(file.CurrentFile).Select(line => line[13..]).ToArray();
            Assert.Equal(
                ["PowerPoint poll slow: 1-2 s", "repeated 2 more times: PowerPoint poll slow: 1-2 s", "next line"],
                lines.Take(3));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_show_ends_with_a_summary_of_its_polls_without_the_poll_that_found_it()
    {
        using var runner = Runner(
            600,
            Taking(5, NoShow),
            Taking(800, Running),
            Taking(10, Running),
            Taking(30, Running),
            Taking(1200, Busy),
            Taking(20, NoShow));

        for (var i = 0; i < 6; i++)
        {
            runner.PollOnce();
        }

        // 800 ms is the poll that found the show and read its notes; the busy poll keeps the show
        Assert.Equal(
            ["show polls: 3, median 30 ms, p95 1200 ms, slowest 1200 ms, failed 1"],
            _log.Lines.Where(line => line.StartsWith("show polls", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_slow_failed_poll_logs_only_its_failure_so_repeats_fold()
    {
        using var runner = Runner(600, Taking(1500, Busy));

        runner.PollOnce();

        Assert.DoesNotContain(_log.Lines, line => line.StartsWith("PowerPoint poll slow", StringComparison.Ordinal));
    }

    [Fact]
    public void Polls_hanging_past_5_s_leave_only_the_hanging_lines_which_repeat_alike()
    {
        TalkRunner? runner = null;
        var poll = () =>
        {
            // The talk thread ticks while the call hangs, then the call returns
            ClockNow += TimeSpan.FromSeconds(5.5);
            runner!.Tick(ClockNow, T0.ToLocalTime() + ClockNow);
            ClockNow += TimeSpan.FromSeconds(0.5);
            return NoShow();
        };
        runner = Runner(600, poll);

        for (var i = 0; i < 3; i++)
        {
            runner.PollOnce();

            // A tick between two polls, as the talk thread does every 250 ms
            runner.Tick(ClockNow, T0.ToLocalTime() + ClockNow);
        }

        runner.Dispose();
        Assert.Equal(
            ["PowerPoint call hanging for 5 s", "PowerPoint call hanging for 5 s", "PowerPoint call hanging for 5 s"],
            _log.Lines.Where(line => line.StartsWith("PowerPoint", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_poll_that_throws_during_a_show_counts_as_failed()
    {
        using var runner = Runner(
            600,
            Taking(5, Running),
            Taking(10, Running),
            Taking(7, () => throw new InvalidOperationException("boom")),
            Taking(5, NoShow));

        for (var i = 0; i < 4; i++)
        {
            runner.PollOnce();
        }

        Assert.Contains("show polls: 2, median 7 ms, p95 10 ms, slowest 10 ms, failed 1", _log.Lines);
    }

    [Fact]
    public void Two_shows_in_a_row_get_a_summary_each_without_their_first_poll()
    {
        using var runner = Runner(
            600,
            Taking(900, Running),
            Taking(10, Running),
            Taking(5, NoShow),
            Taking(700, Running),
            Taking(20, Running),
            Taking(30, Running),
            Taking(5, NoShow));

        for (var i = 0; i < 7; i++)
        {
            runner.PollOnce();
        }

        Assert.Equal(
            [
                "show polls: 1, median 10 ms, p95 10 ms, slowest 10 ms, failed 0",
                "show polls: 2, median 20 ms, p95 30 ms, slowest 30 ms, failed 0",
            ],
            _log.Lines.Where(line => line.StartsWith("show polls", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_show_still_running_at_the_stop_gets_one_summary_before_the_stop_line()
    {
        var runner = Runner(600, Taking(5, Running), Taking(12, Running));
        runner.PollOnce();
        runner.PollOnce();

        runner.Dispose();

        var lines = _log.Lines.ToList();
        var summary = Assert.Single(lines, line => line.StartsWith("show polls", StringComparison.Ordinal));
        Assert.Equal("show polls: 1, median 12 ms, p95 12 ms, slowest 12 ms, failed 0", summary);
        Assert.True(
            lines.IndexOf(summary) < lines.FindIndex(line => line.StartsWith("stopped", StringComparison.Ordinal)),
            "the summary comes before the stop line");
    }

    [Fact]
    public void Without_a_show_there_is_no_summary()
    {
        var runner = Runner(600, Taking(5, NoShow), Taking(5, Busy));
        runner.PollOnce();
        runner.PollOnce();

        runner.Dispose();

        Assert.DoesNotContain(_log.Lines, line => line.StartsWith("show polls", StringComparison.Ordinal));
    }

    [Fact]
    public void Firmware_and_disconnect_update_what_the_tray_shows()
    {
        using var runner = Runner();
        _link.RaiseConnected("COM7");

        _link.RaiseFirmware(new FirmwareLine("v0.1.0"));
        _link.RaiseFirmware(new FirmwareLine("v0.1.0"));

        Assert.Equal("v0.1.0", runner.Firmware);
        Assert.Single(_log.Lines, line => line == "timer firmware v0.1.0");

        _link.RaiseDisconnected();

        Assert.Null(runner.Port);
        Assert.Null(runner.Firmware);
        Assert.Contains("timer disconnected", _log.Lines);
    }

    [Fact]
    public void A_reconnected_timer_gets_the_length_and_the_last_state_at_once()
    {
        using var runner = Runner(600, Running);
        _link.RaiseConnected("COM7");
        _link.RaiseStatus(new TimerStatusLine(30, true));
        Step(runner, T0);
        var lastState = _link.Sent.OfType<StateLine>().Last();
        _link.RaiseDisconnected();
        _link.Clear();

        _link.RaiseConnected("COM7");

        Assert.Equal([new LengthLine(600), lastState], _link.Sent);
    }

    [Fact]
    public void Dispose_stops_the_talk_thread_and_releases_the_link_once()
    {
        var runner = Runner();
        runner.Start();
        Wait.Until(() => _link.Sent.Count > 0, "the first tick of the talk thread");

        runner.Dispose();
        runner.Dispose();

        Assert.True(_link.Started);
        Assert.Equal(1, _link.DisposeCount);
        Assert.Equal("stopped, port released", _log.Lines[^1]);
    }

    // L8: a close the link gave up still holds the port; the stop line must not claim it is free
    [Fact]
    public void Dispose_says_the_release_is_pending_while_a_close_hangs()
    {
        var runner = Runner();
        runner.Start();
        Wait.Until(() => _link.Sent.Count > 0, "the first tick of the talk thread");
        _link.ReleasePending = true;

        runner.Dispose();

        Assert.Equal("stopped, port release pending", _log.Lines[^1]);
    }

    // Auto-start wiring (#72). The fake PowerPoint returns _current, so a test changes the show,
    // its slide and its full name from one step to the next as PowerPoint would

    private static readonly TimerStatusLine Untouched = new(0, false, true);
    private static readonly TimerStatusLine ClockRuns = new(5, true, false);

    private const string LatchReason =
        "first slide change, clock not started by laptop: clock already used since the last 30 min without a show";

    private ShowState? _current;
    private int _second;

    private static ShowState Deck(string name, int slide, int number, string? firstNotes = null) =>
        new(name, slide, [new SlideNotes(1, false, firstNotes), new SlideNotes(2, false, null)], number);

    private TalkRunner FollowingRunner(Func<AutoStartInput, AutoStartResult>? autoStart = null) =>
        new(600, _log.Write, poll: () => new PollResult(true, _current), link: _link, clock: () => ClockNow,
            trigger: autoStart);

    // One step a second, so every tick is periodic and sends the state line
    private void Next(TalkRunner runner, ShowState? show, TimerStatusLine? status = null)
    {
        _current = show;
        if (status is not null)
        {
            _link.RaiseStatus(status);
        }

        Step(runner, T0.AddSeconds(_second++));
    }

    [Fact]
    public void The_trigger_is_ticked_on_every_tick_also_stale_without_a_show_and_disconnected()
    {
        var inputs = new List<AutoStartInput>();
        using var runner = Runner(600, [NoShow, AtMark, Busy, Busy, Busy, Busy, Busy, Busy, Busy, NoShow],
            input =>
            {
                inputs.Add(input);
                return new AutoStartResult(false, []);
            });

        Step(runner, T0);
        _link.RaiseStatus(ClockRuns);
        for (var s = 1; s <= 9; s++)
        {
            Step(runner, T0.AddSeconds(s));
        }

        Assert.Equal(10, inputs.Count);
        Assert.Null(inputs[0].Show);
        Assert.Null(inputs[0].Status);
        Assert.False(inputs[1].Show!.Stale);
        Assert.Equal(2, inputs[1].Show!.SlideIndex);

        // A run=true seen only on a stale tick reaches the trigger all the same
        Assert.True(inputs[8].Show!.Stale);
        Assert.Equal(ClockRuns, inputs[8].Status);
        Assert.Null(inputs[9].Show);
        Assert.Equal(T0.AddSeconds(9).ToLocalTime(), inputs[9].LocalNow);
        Assert.Equal(TimeSpan.FromSeconds(9), inputs[9].Monotonic);
    }

    private TalkRunner Runner(int? length, Func<PollResult>[] polls, Func<AutoStartInput, AutoStartResult> autoStart)
    {
        foreach (var poll in polls)
        {
            _polls.Enqueue(poll);
        }

        return new TalkRunner(length, _log.Write, poll: Poll, link: _link, clock: () => ClockNow, trigger: autoStart);
    }

    [Fact]
    public void The_trigger_gets_the_show_number_the_full_name_per_tick_and_the_first_visible_slide()
    {
        var inputs = new List<AutoStartInput>();
        using var runner = FollowingRunner(input =>
        {
            inputs.Add(input);
            return new AutoStartResult(false, []);
        });
        var hiddenTitle = new ShowState("Presentation1", 2,
            [new SlideNotes(1, true, null), new SlideNotes(2, false, "## session start 14:30")], 3);

        Next(runner, hiddenTitle);
        Next(runner, hiddenTitle with { PresentationName = @"C:\talks\talk.pptx" });

        Assert.Equal(new AutoStartShow(3, "Presentation1", 2, 2, false, new SessionStart(2, new TimeOnly(14, 30))),
            inputs[0].Show);
        Assert.Equal(@"C:\talks\talk.pptx", inputs[1].Show!.PresentationKey);
        Assert.Equal(new TimeOnly(14, 30), runner.NotesStartTime);

        Next(runner, null);
        Assert.Null(runner.NotesStartTime);
    }

    // #136: the open deck's session start reaches the tray before F5, never the trigger; a failed
    // poll keeps it, the show's own value takes over once a show is followed
    [Fact]
    public void The_open_decks_session_start_is_shown_before_the_show_but_never_given_to_the_trigger()
    {
        var inputs = new List<AutoStartInput>();
        var openDeck = new SessionStart(2, new TimeOnly(9, 45));
        var show = new ShowState(@"C:\talks\talk.pptx", 1,
            [new SlideNotes(1, false, null), new SlideNotes(2, false, "## session start 10:15")], 1);
        using var runner = Runner(600,
            [
                () => new PollResult(true, null, openDeck),
                () => new PollResult(false, null),
                () => new PollResult(true, show),
                () => new PollResult(true, null, null),
            ],
            input =>
            {
                inputs.Add(input);
                return new AutoStartResult(false, []);
            });

        Step(runner, T0);
        Assert.Equal(new TimeOnly(9, 45), runner.NotesStartTime);
        Assert.Null(inputs[0].Show);

        Step(runner, T0.AddSeconds(1));
        Assert.Equal(new TimeOnly(9, 45), runner.NotesStartTime);

        Step(runner, T0.AddSeconds(2));
        Assert.Equal(new TimeOnly(10, 15), runner.NotesStartTime);
        Assert.Equal(new TimeOnly(10, 15), inputs[2].Show!.NotesStart!.Time);

        Step(runner, T0.AddSeconds(3));
        Assert.Null(runner.NotesStartTime);
        Assert.All(inputs, input => Assert.Null(input.TrayStartTime));
    }

    [Fact]
    public void The_first_slide_change_sends_the_start_line_after_the_ticks_lines()
    {
        using var runner = FollowingRunner();
        Next(runner, Deck("talk.pptx", 1, 1), Untouched);
        _link.Clear();

        Next(runner, Deck("talk.pptx", 2, 1));

        Assert.IsType<StartLine>(_link.Sent[^1]);
        Assert.Single(_link.Sent, line => line is StartLine);
        Assert.Contains(_link.Sent.Take(_link.Sent.Count - 1), line => line is StateLine);
    }

    // Rule 8: a fault in the trigger must never cost the state keepalive
    [Fact]
    public void A_failing_trigger_is_logged_once_and_the_ticks_still_send()
    {
        using var runner = Runner(600, [NoShow], _ => throw new InvalidOperationException("boom"));

        Step(runner, T0);
        Step(runner, T0.AddSeconds(1));
        Step(runner, T0.AddSeconds(2));

        Assert.Equal([Neutral, Neutral, Neutral], _link.Sent);
        Assert.Single(_log.Lines, line => line == "auto-start failed and was skipped: InvalidOperationException boom");
    }

    [Fact]
    public void Every_tray_set_and_clear_counts_also_the_same_value_again()
    {
        var inputs = new List<AutoStartInput>();
        using var runner = FollowingRunner(input =>
        {
            inputs.Add(input);
            return new AutoStartResult(false, []);
        });
        var time = new TimeOnly(14, 30);

        runner.SetStartTime(time);
        Next(runner, null);
        runner.SetStartTime(time);
        Next(runner, null);
        runner.SetStartTime(null);
        Next(runner, null);

        Assert.Equal(3, runner.TrayGeneration);
        Assert.Null(runner.StartTime);
        Assert.Equal([1, 2, 3], inputs.Select(input => input.TrayGeneration));
        Assert.Equal([time, time, null], inputs.Select(input => input.TrayStartTime));
        Assert.Equal(2, _log.Lines.Count(line => line == "start time set to 14:30 from the tray"));
        Assert.Single(_log.Lines, line => line == "start time cleared from the tray");
    }

    [Fact]
    public void A_runner_with_auto_start_off_never_sends_a_start_line()
    {
        using var runner = FollowingRunner(new AutoStart(enabled: false).Tick);

        Next(runner, Deck("talk.pptx", 1, 1), Untouched);
        Next(runner, Deck("talk.pptx", 2, 1));
        Next(runner, Deck("talk.pptx", 2, 1));

        Assert.DoesNotContain(_link.Sent, line => line is StartLine);
        Assert.Single(_log.Lines, line => line == "auto-start off (--no-auto-start)");
    }

    // Latch key, case 1: Save As while the clock runs; the timer comes back untouched in the same show
    [Fact]
    public void A_save_as_during_a_running_show_keeps_the_latch_in_that_show()
    {
        using var runner = FollowingRunner();
        Next(runner, Deck("Presentation1", 1, 1), ClockRuns);
        Next(runner, Deck(@"C:\talks\talk.pptx", 1, 1));

        Next(runner, Deck(@"C:\talks\talk.pptx", 1, 1), Untouched);
        Next(runner, Deck(@"C:\talks\talk.pptx", 2, 1));
        Next(runner, Deck(@"C:\talks\talk.pptx", 2, 1));

        Assert.DoesNotContain(_link.Sent, line => line is StartLine);
        Assert.Contains(LatchReason, _log.Lines);
    }

    // Latch key, case 2: Save As in show 1 with a running clock, Esc, power cut, Shift+F5 under the new name
    [Fact]
    public void A_new_show_under_the_name_from_a_save_as_in_the_last_show_does_not_start()
    {
        using var runner = FollowingRunner();
        Next(runner, Deck("Presentation1", 1, 1), ClockRuns);
        Next(runner, Deck(@"C:\talks\talk.pptx", 2, 1));
        Next(runner, null);

        // Power cut: the timer drops off the link and comes back untouched
        _link.RaiseDisconnected();
        Next(runner, null);
        _link.RaiseConnected("COM7");
        Next(runner, null, Untouched);

        Next(runner, Deck(@"C:\talks\talk.pptx", 1, 2));
        Next(runner, Deck(@"C:\talks\talk.pptx", 2, 2));
        Next(runner, Deck(@"C:\talks\talk.pptx", 2, 2));

        Assert.DoesNotContain(_link.Sent, line => line is StartLine);
        Assert.Contains(LatchReason, _log.Lines);
    }

    // Formerly the accepted residual N2 (a first save during a demo break gave the next show a new
    // key and a start mid-talk); closed by #120, the latch covers every presentation
    [Fact]
    public void N2_closed_by_120_a_save_as_in_a_break_then_a_new_show_under_the_new_name_does_not_start()
    {
        using var runner = FollowingRunner();
        Next(runner, Deck("Presentation1", 1, 1), ClockRuns);
        Next(runner, Deck("Presentation1", 2, 1));
        Next(runner, null);
        Next(runner, null, Untouched);

        Next(runner, Deck(@"C:\talks\talk.pptx", 1, 2));
        Next(runner, Deck(@"C:\talks\talk.pptx", 2, 2));
        Next(runner, Deck(@"C:\talks\talk.pptx", 2, 2));

        Assert.DoesNotContain(_link.Sent, line => line is StartLine);
        Assert.Contains(LatchReason, _log.Lines);
    }

    // The tray's status is made from what a tick already has: a whole talk costs one poll per step
    // and puts exactly these lines on the wire. The test passed unchanged before there was a status
    [Fact]
    public void A_talk_costs_no_extra_poll_and_no_extra_line()
    {
        var polls = 0;
        using var runner = new TalkRunner(600, _log.Write, poll: () =>
        {
            polls++;
            return new PollResult(true, _current);
        }, link: _link, clock: () => ClockNow);
        _link.RaiseConnected("COM7");
        var title = OnMark with { SlideIndex = 1 };

        Next(runner, null, Untouched);
        Next(runner, title);
        Next(runner, OnMark);
        Next(runner, OnMark, new TimerStatusLine(60, true, false));
        _link.RaiseDisconnected();
        Next(runner, OnMark);
        _link.RaiseConnected("COM7");
        Next(runner, OnMark, new TimerStatusLine(61, false, false));
        Next(runner, OnMark, new TimerStatusLine(62, true, false));
        Next(runner, null);
        Next(runner, null);

        Assert.Equal(9, polls);
        Assert.Equal(
            [
                "L", "neutral", // connect, no show
                "neutral", // title slide, no mark reached
                "red", "start", // first slide change
                "green", // clock runs, on plan
                "green", // timer gone, last state kept
                "L", "green", "neutral", // reconnect replay, clock restored paused
                "green", // resumed
                "ended", // show over, the length argument stays
                "neutral",
            ],
            _link.Sent.Select(line => line switch
            {
                LengthLine => "L",
                StartLine => "start",
                EndedLine => "ended",
                StateLine state when state.Color == ColorScheme.Default.Neutral => "neutral",
                StateLine state when state.Color == ColorScheme.Default.Green => "green",
                StateLine state when state.Color == ColorScheme.Default.Red => "red",
                _ => line.ToString(),
            }));
    }

    private readonly List<AutoStartInput> _inputs = [];

    private AutoStartResult Record(AutoStartInput input)
    {
        _inputs.Add(input);
        return new AutoStartResult(false, []);
    }

    [Fact]
    public void The_trigger_still_runs_when_the_tick_fails()
    {
        using var runner = FollowingRunner(Record);
        _link.WhileSending = line =>
        {
            if (line is not StartLine)
            {
                throw new InvalidOperationException("port gone");
            }
        };

        Next(runner, null);

        Assert.Contains("tick failed and was skipped: InvalidOperationException port gone", _log.Lines);
        Assert.Single(_inputs);
    }

    [Fact]
    public void After_a_disconnect_the_trigger_sees_no_timer()
    {
        using var runner = FollowingRunner(Record);
        Next(runner, Deck("talk.pptx", 1, 1), Untouched);

        _link.RaiseDisconnected();
        Next(runner, Deck("talk.pptx", 1, 1));

        Assert.Equal(Untouched, _inputs[0].Status);
        Assert.Null(_inputs[1].Status);
    }

    [Fact]
    public void The_first_start_line_written_in_a_window_and_every_failed_write_are_logged()
    {
        using var runner = FollowingRunner();
        _link.RaiseConnected("COM7");
        Next(runner, Deck("talk.pptx", 1, 1), Untouched);
        var failures = 1;
        _link.Fails = line => line is StartLine && failures-- > 0;

        Next(runner, Deck("talk.pptx", 2, 1));
        Next(runner, Deck("talk.pptx", 2, 1));
        Next(runner, Deck("talk.pptx", 2, 1));

        Assert.Single(_log.Lines, line => line == "start line not written: write failed");
        Assert.Single(_log.Lines, line => line == "start line sent (slide change)");
        Assert.Equal(2, _link.Sent.Count(line => line is StartLine));
    }

    [Fact]
    public void A_start_line_without_a_timer_connected_is_logged_as_not_written()
    {
        using var runner = FollowingRunner();
        _link.Fails = line => line is StartLine;
        Next(runner, Deck("talk.pptx", 1, 1), Untouched);

        Next(runner, Deck("talk.pptx", 2, 1));

        Assert.Contains("start line not written: no timer connected", _log.Lines);
        Assert.DoesNotContain(_log.Lines, line => line.StartsWith("start line sent", StringComparison.Ordinal));
    }

    // Plan S6: a click-through backstage that started the clock shows in the log at the show end
    [Fact]
    public void A_show_ending_with_the_laptop_started_clock_still_running_is_logged_once()
    {
        using var runner = FollowingRunner();
        Next(runner, Deck("talk.pptx", 1, 1), Untouched);
        Next(runner, Deck("talk.pptx", 2, 1));
        Next(runner, Deck("talk.pptx", 2, 1), ClockRuns);

        Next(runner, null);
        Next(runner, null);

        Assert.Single(_log.Lines, line => line == "slide show ended, clock still running from the laptop start");
    }

    [Fact]
    public void A_run_before_any_show_was_followed_does_not_latch()
    {
        using var runner = FollowingRunner();
        Next(runner, null, ClockRuns);
        Next(runner, null, Untouched);

        Next(runner, Deck("talk.pptx", 1, 1));
        Next(runner, Deck("talk.pptx", 2, 1));

        Assert.Single(_link.Sent, line => line is StartLine);
    }

    // The switch through the same path Program takes, not by handing in a disabled trigger
    [Theory]
    [InlineData(new string[0], true)]
    [InlineData(new[] { "--no-auto-start" }, false)]
    public void The_no_auto_start_switch_reaches_the_runner(string[] args, bool enabled)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"speaker-buddy-tests-{Guid.NewGuid():N}");
        try
        {
            using var runner = Program.CreateRunner(CommandLine.Parse(args), new FileLog(folder, () => T0));

            Assert.Equal(enabled, runner.AutoStartEnabled);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    // Brightness (#9)

    private int[] SentBrightness() => [.. _link.Sent.OfType<BrightnessLine>().Select(line => line.Percent)];

    [Fact]
    public void A_brightness_goes_out_once_per_second_until_the_timer_reports_it()
    {
        using var runner = Runner();
        _link.RaiseConnected("COM7");
        _link.RaiseStatus(new TimerStatusLine(0, false, true, 80));
        Step(runner, T0);
        Assert.Empty(SentBrightness());

        runner.SetBrightness(45);
        for (var ms = 250; ms <= 1500; ms += 250)
        {
            Step(runner, T0.AddMilliseconds(ms));
        }

        Assert.Equal([45, 45], SentBrightness());

        _link.RaiseStatus(new TimerStatusLine(0, false, true, 45));
        for (var ms = 1750; ms <= 8000; ms += 250)
        {
            Step(runner, T0.AddMilliseconds(ms));
        }

        Assert.Equal([45, 45], SentBrightness());
        Assert.Single(_log.Lines, line => line == "brightness 45% confirmed by the timer");
    }

    [Fact]
    public void An_unconfirmed_brightness_is_given_up_after_five_seconds()
    {
        using var runner = Runner();
        _link.RaiseConnected("COM7");
        _link.RaiseStatus(new TimerStatusLine(0, false, true, 80));
        runner.SetBrightness(45);
        for (var ms = 0; ms <= 9000; ms += 250)
        {
            Step(runner, T0.AddMilliseconds(ms));
        }

        Assert.Equal(5, SentBrightness().Length);
        Assert.Single(_log.Lines, line => line == "brightness 45% not confirmed by the timer");
    }

    // Firmware up to v0.3.0 reports no brightness: it must never get the line
    [Fact]
    public void Old_firmware_never_gets_a_brightness_line()
    {
        using var runner = Runner();
        _link.RaiseConnected("COM7");
        _link.RaiseStatus(new TimerStatusLine(0, false, true));
        runner.SetBrightness(45);
        for (var ms = 0; ms <= 6000; ms += 250)
        {
            Step(runner, T0.AddMilliseconds(ms));
        }

        Assert.Empty(SentBrightness());
    }

    [Fact]
    public void A_lost_timer_drops_an_open_pick()
    {
        using var runner = Runner();
        _link.RaiseConnected("COM7");
        _link.RaiseStatus(new TimerStatusLine(0, false, true, 80));
        runner.SetBrightness(45);
        _link.RaiseDisconnected();
        _link.RaiseConnected("COM7");
        _link.RaiseStatus(new TimerStatusLine(0, false, true, 80));
        Step(runner, T0);

        Assert.Empty(SentBrightness());
    }

    // Back to the reported value while the pick before it is still on its way: the last line on the
    // wire decides, so it has to go out although the timer still reports that value
    [Fact]
    public void A_quick_change_back_is_sent_too()
    {
        using var runner = Runner();
        _link.RaiseConnected("COM7");
        _link.RaiseStatus(new TimerStatusLine(0, false, true, 80));
        runner.SetBrightness(45);
        Step(runner, T0);
        runner.SetBrightness(80);
        Step(runner, T0.AddMilliseconds(250));
        Step(runner, T0.AddMilliseconds(500));

        Assert.Equal([45, 80], SentBrightness());
    }

    [Fact]
    public void A_failed_brightness_write_is_repeated_after_a_second()
    {
        using var runner = Runner();
        _link.RaiseConnected("COM7");
        _link.RaiseStatus(new TimerStatusLine(0, false, true, 80));
        var failures = 1;
        _link.Fails = line => line is BrightnessLine && failures-- > 0;
        runner.SetBrightness(45);
        Step(runner, T0);
        Assert.Empty(SentBrightness());

        Step(runner, T0.AddMilliseconds(750));
        Assert.Empty(SentBrightness());

        Step(runner, T0.AddMilliseconds(1000));
        Assert.Equal([45], SentBrightness());
    }

    // The next timer may be another board with older firmware
    [Fact]
    public void A_pick_never_reaches_a_timer_without_brightness_after_a_reconnect()
    {
        using var runner = Runner();
        _link.RaiseConnected("COM7");
        _link.RaiseStatus(new TimerStatusLine(0, false, true, 80));
        Step(runner, T0);
        _link.RaiseDisconnected();

        // Picked in a menu that was still open when the timer went
        runner.SetBrightness(45);
        Step(runner, T0.AddMilliseconds(250));
        _link.RaiseConnected("COM8");
        _link.RaiseStatus(new TimerStatusLine(0, false, true));
        for (var ms = 500; ms <= 7000; ms += 250)
        {
            Step(runner, T0.AddMilliseconds(ms));
        }

        Assert.Empty(SentBrightness());
        Assert.Single(_log.Lines, line => line == "brightness 45% not confirmed by the timer");
    }

    [Fact]
    public void A_pick_without_a_timer_goes_out_only_within_its_five_seconds()
    {
        using var runner = Runner();
        runner.SetBrightness(45);
        Step(runner, T0);
        Step(runner, T0.AddSeconds(6));
        _link.RaiseConnected("COM7");
        _link.RaiseStatus(new TimerStatusLine(0, false, true, 80));
        Step(runner, T0.AddSeconds(7));

        Assert.Empty(SentBrightness());
    }

    [Fact]
    public void A_throwing_brightness_send_never_stops_the_state_lines()
    {
        using var runner = Runner();
        _link.RaiseConnected("COM7");
        _link.RaiseStatus(new TimerStatusLine(0, false, true, 80));
        _link.WhileSending = line =>
        {
            if (line is BrightnessLine)
            {
                throw new InvalidOperationException("broken");
            }
        };
        runner.SetBrightness(45);
        for (var ms = 0; ms <= 5000; ms += 250)
        {
            Step(runner, T0.AddMilliseconds(ms));
        }

        Assert.Equal(6, _link.Sent.OfType<StateLine>().Count());
        Assert.Single(_log.Lines, line => line == "brightness failed and was dropped: InvalidOperationException broken");
    }

    // The same talk with and without picks while the clock runs: every other line and its place in the
    // order are the same
    [Fact]
    public void A_pick_while_the_clock_runs_changes_no_other_line()
    {
        var without = SentDuringTalk(pick: false);
        var with = SentDuringTalk(pick: true);

        Assert.Equal([45, 100], with.OfType<BrightnessLine>().Select(line => line.Percent));
        Assert.Equal(without, with.Where(line => line is not BrightnessLine));
        Assert.Contains(without, line => line is StateLine { Deviation: not null });
        Assert.Contains(without, line => line is EndedLine);
    }

    private static List<ProtocolLine> SentDuringTalk(bool pick)
    {
        var link = new FakeTimerLink();
        var show = OnMark;
        using var runner = new TalkRunner(null, _ => { }, poll: () => new PollResult(true, show), link: link,
            clock: () => TimeSpan.Zero);
        link.RaiseConnected("COM7");
        var brightness = 80;
        for (var ms = 0; ms <= 100_000; ms += 250)
        {
            if (pick && ms is 20_000 or 70_000)
            {
                runner.SetBrightness(ms < 50_000 ? 45 : 100);
            }

            if (ms == 95_000)
            {
                show = null;
            }

            link.RaiseStatus(new TimerStatusLine(ms / 1000, true, false, brightness));
            runner.PollOnce();
            runner.Tick(TimeSpan.FromMilliseconds(ms), T0.AddMilliseconds(ms).ToLocalTime());

            // The timer applies the line and reports it with its next status
            brightness = link.Sent.OfType<BrightnessLine>().LastOrDefault()?.Percent ?? brightness;
        }

        return [.. link.Sent];
    }
}
