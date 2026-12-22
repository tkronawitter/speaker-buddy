using SpeakerBuddy.Core;

namespace SpeakerBuddy.App.Tests;

public class StatusTextTests
{
    private static readonly DateTime Now = new(2026, 1, 1, 14, 0, 0, DateTimeKind.Local);
    private static readonly TimeOnly Ahead = new(14, 30);
    private static readonly TimeOnly Gone = new(13, 30);
    private static readonly TimerStatusLine Untouched = new(0, false, true);

    // Connected, clock at 0, a show followed, nothing that hinders a start
    private static readonly TalkStatus Ready =
        new(Now, Untouched, ShowPhase.Following, 6, true, null, null, false, false, false);

    private static readonly TimerStatusLine?[] Timers =
    [
        null, Untouched, new(0, false, false), new(0, false), new(0, true, false), new(90, false, false), new(90, true),
    ];

    private static readonly bool[] Both = [false, true];

    // Every status the texts can tell apart
    private static IEnumerable<TalkStatus> AllStatuses() =>
        from timer in Timers
        from show in Enum.GetValues<ShowPhase>()
        from marks in new[] { 0, 1, 9999 }
        from enabled in Both
        from tray in new TimeOnly?[] { null, Ahead, Gone }
        from notes in new TimeOnly?[] { null, Ahead, Gone }
        from latched in Both
        from spent in Both
        from missed in Both
        select new TalkStatus(Now, timer, show, marks, enabled, tray, notes, latched, spent, missed);

    // 127 is the longest real text, all that Windows takes; a longer one would reach the cut and lose its end
    [Fact]
    public void Every_tooltip_fits_without_the_cut()
    {
        var longest =
            (from status in AllStatuses().Append(null)
             from connected in Both
             from lost in Both
             select StatusText.Tooltip(status, connected, lost)).MaxBy(text => text.Length)!;

        Assert.True(longest.Length == 127, $"{longest.Length}: {longest}");
        Assert.Equal(
            "Speaker Buddy: timer connected, following the slide show, colours off until it ends, 14:30 passed, first slide change starts it",
            StatusText.Tooltip(Ready with { Show = ShowPhase.TimeLost, NotesStart = Ahead, StartMissed = true }, true, false));
    }

    [Fact]
    public void The_latched_clock_is_never_promised_a_start()
    {
        foreach (var status in AllStatuses().Where(status => status.Latched && status.AutoStartEnabled))
        {
            foreach (var connected in Both)
            {
                Assert.Equal(connected && status.ClockUntouched ? "tap the timer to start the clock" : null,
                    StatusText.Start(status, connected, lost: false));
                var tooltip = StatusText.Tooltip(status, connected, lost: false);
                Assert.DoesNotContain("clock starts", tooltip, StringComparison.Ordinal);
                Assert.DoesNotContain("slide change", tooltip, StringComparison.Ordinal);
                Assert.DoesNotContain("14:30", tooltip, StringComparison.Ordinal);
                Assert.DoesNotContain("13:30", tooltip, StringComparison.Ordinal);
            }
        }
    }

    // A clock the laptop knows nothing about may be running, and a tap would pause it
    [Fact]
    public void No_text_advises_a_tap_unless_a_connected_timer_has_reported()
    {
        foreach (var status in AllStatuses().Append(null))
        {
            foreach (var connected in Both.Where(connected => !connected || status?.Timer is null))
            {
                foreach (var lost in Both)
                {
                    var texts = new List<string>
                    {
                        StatusText.Tooltip(status, connected, lost),
                        StatusText.CascadeLine(status, connected, lost),
                        StatusText.Timer(connected, lost),
                    };
                    if (status is not null)
                    {
                        texts.Add(StatusText.Show(status, connected));
                    }

                    Assert.All(texts, text => Assert.DoesNotContain("tap ", text, StringComparison.OrdinalIgnoreCase));
                }
            }
        }
    }

    [Fact]
    public void The_cascade_says_why_there_is_no_start_text()
    {
        var latched = Ready with { Latched = true };
        var gone = latched with { Timer = null };

        Assert.Equal("Tap the timer to start the clock", StatusText.CascadeLine(latched, true, false));
        Assert.Equal("Starting", StatusText.CascadeLine(null, false, false));
        Assert.Equal("Starting", StatusText.CascadeLine(gone, true, false));
        Assert.Equal("Waiting for the timer: check the USB cable", StatusText.CascadeLine(gone, false, false));
        Assert.Equal("Timer connection lost", StatusText.CascadeLine(gone, false, true));
        Assert.Equal("Clock already started", StatusText.CascadeLine(latched with { Timer = new(90, false, false) }, true, false));
        Assert.Equal("Clock starts at the first slide change", StatusText.CascadeLine(Ready with { Timer = null }, false, false));
    }

    [Fact]
    public void The_start_text_names_the_time_and_its_source()
    {
        Assert.Equal("clock starts at 14:30 (notes)", StatusText.Start(Ready with { NotesStart = Ahead }, true, false));
        Assert.Equal("clock starts at 14:30 (menu)", StatusText.Start(Ready with { TrayStart = Ahead, NotesStart = Gone }, true, false));
        Assert.Equal("clock starts at the first slide change", StatusText.Start(Ready, true, false));
        Assert.Equal("13:30 passed, first slide change starts it", StatusText.Start(Ready with { NotesStart = Gone }, true, false));
        Assert.Equal("14:30 passed, first slide change starts it",
            StatusText.Start(Ready with { NotesStart = Ahead, StartMissed = true }, true, false));
        Assert.Equal("auto-start off, tap the timer to start",
            StatusText.Start(Ready with { AutoStartEnabled = false, Latched = true }, true, false));
    }

    // The limits are AutoStart's: 60 s of grace, and 12 h until the next day's time counts
    [Theory]
    [InlineData(13, 59, 1, "AtStartTime")]
    [InlineData(13, 59, 0, "Passed")]
    [InlineData(2, 0, 1, "Passed")]
    [InlineData(2, 0, 0, "AtStartTime")]
    public void A_start_time_is_passed_from_60_s_to_12_h_behind(int hour, int minute, int second, string expected)
    {
        var status = Ready with { TrayStart = new TimeOnly(hour, minute, second) };

        Assert.Equal(expected, StatusText.Hint(status, true).ToString());
        Assert.Equal(expected, StatusText.Hint(status, false).ToString());
    }

    [Fact]
    public void A_connected_timer_that_would_not_obey_asks_for_a_tap()
    {
        var pending = Ready with { NotesStart = Ahead };

        Assert.Equal(StartHint.TapTimer, StatusText.Hint(pending with { Timer = new(0, false) }, true));
        Assert.Equal(StartHint.TapTimer, StatusText.Hint(pending with { Timer = new(0, false, false) }, true));
        Assert.Equal(StartHint.TapTimer, StatusText.Hint(Ready with { ShowSpent = true }, true));
        Assert.Equal(StartHint.TapTimer, StatusText.Hint(Ready with { NotesStart = Gone, ShowSpent = true }, true));
    }

    // A show that can no longer start the clock promises nothing, with or without a timer
    [Fact]
    public void A_spent_show_asks_for_a_tap_also_without_a_timer()
    {
        var spent = Ready with { Timer = null, ShowSpent = true };

        Assert.Equal(StartHint.TapTimer, StatusText.Hint(spent with { NotesStart = Ahead }, false));
        Assert.Equal(StartHint.TapTimer, StatusText.Hint(spent with { NotesStart = Gone }, false));
        Assert.Equal(StartHint.TapTimer, StatusText.Hint(spent, false));
        Assert.Equal(StartHint.FirstSlideChange, StatusText.Hint(spent with { ShowSpent = false }, false));
    }

    [Fact]
    public void Auto_start_off_is_said_only_while_the_clock_waits()
    {
        const string Off = ", auto-start off, tap the timer to start";
        var off = Ready with { AutoStartEnabled = false };

        Assert.EndsWith(Off, StatusText.Tooltip(off, true, false), StringComparison.Ordinal);
        Assert.DoesNotContain("auto-start", StatusText.Tooltip(off with { Timer = null }, false, false), StringComparison.Ordinal);
        Assert.DoesNotContain("auto-start", StatusText.Tooltip(off with { Timer = new(90, true, false) }, true, false), StringComparison.Ordinal);
        Assert.DoesNotContain("auto-start", StatusText.Tooltip(off with { Timer = null }, false, true), StringComparison.Ordinal);
    }

    [Fact]
    public void The_tooltip_shows_the_show_only_with_a_timer_and_the_start_only_while_it_matters()
    {
        Assert.Equal("Speaker Buddy: starting", StatusText.Tooltip(null, true, false));
        Assert.Equal(
            "Speaker Buddy: timer connected, following the slide show, 6 time marks, clock starts at the first slide change",
            StatusText.Tooltip(Ready, true, false));
        Assert.Equal("Speaker Buddy: timer connected, following the slide show, 6 time marks",
            StatusText.Tooltip(Ready with { Timer = new(90, true, false) }, true, true));
        Assert.Equal("Speaker Buddy: waiting for the timer, check the USB cable, clock starts at the first slide change",
            StatusText.Tooltip(Ready with { Timer = null }, false, false));
        // The lost timer's clock may still run: nothing about a start or a tap
        Assert.Equal("Speaker Buddy: timer connection lost, check the USB cable",
            StatusText.Tooltip(Ready with { Timer = null }, false, true));
    }

    [Theory]
    [InlineData(0, "following the slide show, no time marks")]
    [InlineData(1, "following the slide show, 1 time mark")]
    [InlineData(2, "following the slide show, 2 time marks")]
    public void The_marks_are_counted_in_words(int marks, string expected)
    {
        Assert.Equal(expected, StatusText.Show(Ready with { Marks = marks }, true));
    }

    [Theory]
    [InlineData("timer connected", "Timer connected")]
    [InlineData("PowerPoint not responding, check for an open dialog", "PowerPoint not responding: check for an open dialog")]
    [InlineData("a, b, c", "A: b, c")]
    public void The_menu_form_has_a_capital_and_a_colon(string text, string expected)
    {
        Assert.Equal(expected, StatusText.Menu(text));
    }

    [Fact]
    public void The_version_line_leaves_out_what_is_unknown()
    {
        Assert.Equal("Speaker Buddy v1.2.0, timer v0.1.0 on COM7", StatusText.Versions("v1.2.0", "v0.1.0", "COM7"));
        Assert.Equal("Speaker Buddy v1.2.0, timer on COM7", StatusText.Versions("v1.2.0", null, "COM7"));
        Assert.Equal("Speaker Buddy v1.2.0", StatusText.Versions("v1.2.0", null, null));
        Assert.Equal("Speaker Buddy", StatusText.Versions("unknown", null, null));
    }
}
