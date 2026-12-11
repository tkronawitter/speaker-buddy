using SpeakerBuddy.Core;

namespace SpeakerBuddy.App.Tests;

public sealed class TrayContextTests : IDisposable
{
    [Fact]
    public void The_tooltip_says_waiting_without_a_timer()
    {
        Assert.Equal($"Speaker Buddy {AppVersion.Current}: waiting for the timer", TrayContext.Tooltip(null, null));
    }

    [Fact]
    public void The_tooltip_names_the_port_and_the_firmware_once_known()
    {
        Assert.Equal($"Speaker Buddy {AppVersion.Current}: connected on COM7", TrayContext.Tooltip("COM7", null));
        Assert.Equal($"Speaker Buddy {AppVersion.Current}: connected on COM7, timer v0.1.0",
            TrayContext.Tooltip("COM7", "v0.1.0"));
    }

    [Fact]
    public void The_tooltip_stays_within_the_127_characters_windows_accepts()
    {
        var text = TrayContext.Tooltip(new string('P', 100), new string('f', 40));

        Assert.Equal(127, text.Length);
    }

    [Theory]
    [InlineData("speaker-buddy.ico")]
    [InlineData("speaker-buddy-waiting.ico")]
    public void Both_tray_icons_are_embedded_in_the_notification_area_size(string name)
    {
        using var icon = TrayContext.LoadIcon(name);

        Assert.Equal(SystemInformation.SmallIconSize, icon.Size);
    }

    [Fact]
    public void A_missing_icon_fails_loudly()
    {
        Assert.Throws<InvalidOperationException>(() => TrayContext.LoadIcon("missing.ico"));
    }

    private const string LogFile = @"C:\logs\speaker-buddy-2026-01-01.log";

    private readonly MemoryLog _log = new();
    private readonly FakeTimerLink _link = new();
    private readonly List<string> _opened = [];
    private TalkRunner? _runner;

    // Program disposes the runner after the tray ends; here the test does, so no talk thread outlives it
    public void Dispose() => _runner?.Dispose();

    private TrayContext Tray(Action<string>? openFile = null, Action? releaseGuard = null,
                             Func<DateTime>? now = null, ShowState? show = null, bool autoStart = true,
                             WaitHandle? stopRequest = null)
    {
        _runner = new TalkRunner(600, _log.Write, poll: () => new PollResult(true, show), link: _link, autoStart: autoStart);
        return new TrayContext(_runner, _log.Write, () => LogFile, openFile ?? _opened.Add, releaseGuard, now, stopRequest);
    }

    // #52: the installer stops the tray through the stop signal the same way as the menu item
    [Fact]
    public void A_stop_request_from_outside_stops_like_the_menu_item()
    {
        Sta.Run(() =>
        {
            using var request = new ManualResetEvent(false);
            var released = false;
            using var tray = Tray(releaseGuard: () => released = true, stopRequest: request);
            var ended = false;
            tray.ThreadExit += (_, _) => ended = true;

            Assert.False(tray.CheckStopRequest());
            Assert.Equal(0, _link.DisposeCount);

            request.Set();
            Assert.True(tray.CheckStopRequest());

            Assert.True(released);
            Assert.Equal(1, _link.DisposeCount);
            Assert.False(tray.NotifyIcon.Visible);
            Assert.True(ended);
            Assert.Contains("stop requested from outside (installer or uninstaller)", _log.Lines);
            Assert.Contains("stopped, port released", _log.Lines);
        });
    }

    [Fact]
    public void Without_a_stop_signal_the_tray_never_stops_by_itself()
    {
        Sta.Run(() =>
        {
            using var tray = Tray();

            Assert.False(tray.CheckStopRequest());
            Assert.Equal(0, _link.DisposeCount);
        });
    }

    // #74: a restart right after "Stop" must find the guard free, not wait for the teardown
    [Fact]
    public void Stop_releases_the_single_instance_guard_before_the_teardown()
    {
        Sta.Run(() =>
        {
            var linkDisposedAtRelease = -1;
            using var tray = Tray(releaseGuard: () => linkDisposedAtRelease = _link.DisposeCount);

            Item(tray, "Stop and release port").PerformClick();

            Assert.Equal(0, linkDisposedAtRelease);
            Assert.Equal(1, _link.DisposeCount);
        });
    }

    [Fact]
    public void A_failing_guard_release_is_logged_and_the_stop_goes_on()
    {
        Sta.Run(() =>
        {
            using var tray = Tray(releaseGuard: () => throw new ApplicationException("not owned"));

            Item(tray, "Stop and release port").PerformClick();

            Assert.Contains("releasing the single-instance guard failed: ApplicationException not owned", _log.Lines);
            Assert.Equal(1, _link.DisposeCount);
        });
    }

    private static ToolStripItem Item(TrayContext tray, string text) =>
        tray.NotifyIcon.ContextMenuStrip!.Items.Cast<ToolStripItem>().Single(item => item.Text == text);

    [Fact]
    public void The_tray_starts_the_runner_and_shows_the_waiting_icon_with_the_menu()
    {
        Sta.Run(() =>
        {
            using var tray = Tray();

            Assert.True(_link.Started);
            Assert.True(tray.NotifyIcon.Visible);
            Assert.False(tray.ShowsConnected);
            Assert.Equal(
                ["Start time", string.Empty, "Open log", string.Empty, "Stop and release port"],
                tray.NotifyIcon.ContextMenuStrip!.Items.Cast<ToolStripItem>().Select(item => item.Text ?? string.Empty));
            Assert.IsType<ToolStripSeparator>(tray.NotifyIcon.ContextMenuStrip.Items[1]);
            Assert.IsType<ToolStripSeparator>(tray.NotifyIcon.ContextMenuStrip.Items[3]);
        });
    }

    [Fact]
    public void The_status_follows_the_connection_of_the_timer()
    {
        Sta.Run(() =>
        {
            using var tray = Tray();

            _link.RaiseConnected("COM7");
            _link.RaiseFirmware(new FirmwareLine("v0.1.0"));
            tray.ShowStatus();

            Assert.True(tray.ShowsConnected);
            Assert.Equal(TrayContext.Tooltip("COM7", "v0.1.0"), tray.NotifyIcon.Text);

            _link.RaiseDisconnected();
            tray.ShowStatus();

            Assert.False(tray.ShowsConnected);
            Assert.Equal(TrayContext.Tooltip(null, null), tray.NotifyIcon.Text);
        });
    }

    [Fact]
    public void Open_log_opens_todays_log_file_and_notes_it_in_the_log()
    {
        Sta.Run(() =>
        {
            using var tray = Tray();

            Item(tray, "Open log").PerformClick();

            Assert.Equal([LogFile], _opened);
            Assert.Contains("log opened from the tray", _log.Lines);
        });
    }

    public static TheoryData<Exception> OpenFailures => new()
    {
        new System.ComponentModel.Win32Exception(1155, "No application is associated with the specified file"),
        new FileNotFoundException("The log file is gone"),
    };

    [Theory]
    [MemberData(nameof(OpenFailures))]
    public void A_log_that_cannot_be_opened_is_logged_instead(Exception failure)
    {
        Sta.Run(() =>
        {
            using var tray = Tray(_ => throw failure);

            Item(tray, "Open log").PerformClick();

            Assert.Equal($"opening the log failed: {failure.Message}", _log.Lines[^1]);
        });
    }

    [Fact]
    public void Stop_releases_the_port_hides_the_icon_and_ends_the_tray()
    {
        Sta.Run(() =>
        {
            using var tray = Tray();
            var ended = false;
            tray.ThreadExit += (_, _) => ended = true;

            Item(tray, "Stop and release port").PerformClick();

            Assert.Equal(1, _link.DisposeCount);
            Assert.Contains("stopped, port released", _log.Lines);
            Assert.False(tray.NotifyIcon.Visible);
            Assert.True(ended);
        });
    }

    // Start time cascade (#72, plan section "Tray")

    private static Func<DateTime> At(int hour, int minute, int second = 0) =>
        () => new DateTime(2026, 1, 1, hour, minute, second, DateTimeKind.Local);

    private static List<ToolStripItem> Cascade(TrayContext tray)
    {
        tray.BuildStartTimeMenu();
        return tray.StartTimeMenu.DropDownItems.Cast<ToolStripItem>().ToList();
    }

    private static List<string> Texts(IEnumerable<ToolStripItem> items) => items.Select(item => item.Text ?? string.Empty).ToList();

    private static ToolStripMenuItem Hour(TrayContext tray, string text) =>
        tray.StartTimeMenu.DropDownItems.OfType<ToolStripMenuItem>().Single(item => item.Text == text);

    private static ToolStripMenuItem Minute(TrayContext tray, string hour, string minute) =>
        Hour(tray, hour).DropDownItems.OfType<ToolStripMenuItem>().Single(item => item.Text == minute);

    private static ShowState DeckStartingAt(string time) =>
        new(@"C:\talks\talk.pptx", 1, [new SlideNotes(1, false, $"## session start {time}")], 1);

    private static IEnumerable<ToolStripMenuItem> Checked(TrayContext tray) =>
        tray.StartTimeMenu.DropDownItems.OfType<ToolStripMenuItem>()
            .SelectMany(hour => hour.DropDownItems.OfType<ToolStripMenuItem>().Prepend(hour))
            .Where(item => item.Checked);

    [Fact]
    public void The_cascade_at_22_47_offers_four_hours_from_the_current_one_and_the_minutes_still_ahead()
    {
        Sta.Run(() =>
        {
            using var tray = Tray(now: At(22, 47));

            var items = Cascade(tray);

            Assert.Equal(
                ["Active: none (first slide change)", string.Empty, "22:00", "23:00", "00:00", "01:00", string.Empty, "Clear"],
                Texts(items));
            Assert.False(items[0].Enabled);
            Assert.IsType<ToolStripSeparator>(items[1]);
            Assert.IsType<ToolStripSeparator>(items[6]);
            Assert.False(items[7].Enabled);
            Assert.Equal([":50", ":55"], Texts(Hour(tray, "22:00").DropDownItems.Cast<ToolStripItem>()));
            Assert.Equal(
                [":00", ":05", ":10", ":15", ":20", ":25", ":30", ":35", ":40", ":45", ":50", ":55"],
                Texts(Hour(tray, "00:00").DropDownItems.Cast<ToolStripItem>()));
            Assert.Empty(Checked(tray));
        });
    }

    // The current minute counts as past: picking it would start the clock at once (known late)
    [Fact]
    public void The_current_minute_is_not_offered()
    {
        Sta.Run(() =>
        {
            using var tray = Tray(now: At(22, 50, 30));

            Cascade(tray);

            Assert.Equal([":55"], Texts(Hour(tray, "22:00").DropDownItems.Cast<ToolStripItem>()));
        });
    }

    [Fact]
    public void An_hour_with_no_minute_left_is_skipped_and_the_list_wraps_at_midnight()
    {
        Sta.Run(() =>
        {
            using var tray = Tray(now: At(23, 56));

            var items = Cascade(tray);

            Assert.Equal(["00:00", "01:00", "02:00", "03:00"], Texts(items.Skip(2).Take(4)));
            Assert.Equal(12, Hour(tray, "00:00").DropDownItems.Count);
        });
    }

    [Fact]
    public void Picking_a_minute_sets_the_tray_value_which_is_checked_and_clear_removes_it()
    {
        Sta.Run(() =>
        {
            using var tray = Tray(now: At(22, 47));
            Cascade(tray);

            Minute(tray, "23:00", ":15").PerformClick();
            var items = Cascade(tray);

            Assert.Equal(new TimeOnly(23, 15), _runner!.StartTime);
            Assert.Contains("start time set to 23:15 from the tray", _log.Lines);
            Assert.Equal("Active: 23:15 (tray)", items[0].Text);
            Assert.Equal([Hour(tray, "23:00"), Minute(tray, "23:00", ":15")], Checked(tray));
            Assert.True(items[^1].Enabled);

            items[^1].PerformClick();
            items = Cascade(tray);

            Assert.Null(_runner.StartTime);
            Assert.Contains("start time cleared from the tray", _log.Lines);
            Assert.Equal("Active: none (first slide change)", items[0].Text);
            Assert.Empty(Checked(tray));
        });
    }

    [Fact]
    public void A_notes_value_on_the_grid_is_checked_with_its_source()
    {
        Sta.Run(() =>
        {
            using var tray = Tray(now: At(22, 47), show: DeckStartingAt("23:30"));
            Wait.Until(() => _runner!.NotesStartTime is not null, "the notes start time");

            var items = Cascade(tray);

            Assert.Equal("Active: 23:30 (notes)", items[0].Text);
            Assert.Equal([Hour(tray, "23:00"), Minute(tray, "23:00", ":30")], Checked(tray));
            Assert.False(items[^1].Enabled);
        });
    }

    [Fact]
    public void A_notes_value_off_the_grid_is_shown_but_nothing_is_checked()
    {
        Sta.Run(() =>
        {
            using var tray = Tray(now: At(22, 47), show: DeckStartingAt("23:32"));
            Wait.Until(() => _runner!.NotesStartTime is not null, "the notes start time");

            var items = Cascade(tray);

            Assert.Equal("Active: 23:32 (notes)", items[0].Text);
            Assert.Empty(Checked(tray));
        });
    }

    [Fact]
    public void A_tray_value_wins_over_the_notes_value()
    {
        Sta.Run(() =>
        {
            using var tray = Tray(now: At(22, 47), show: DeckStartingAt("23:30"));
            Wait.Until(() => _runner!.NotesStartTime is not null, "the notes start time");

            _runner!.SetStartTime(new TimeOnly(0, 5));
            var items = Cascade(tray);

            Assert.Equal("Active: 00:05 (tray)", items[0].Text);
            Assert.Equal([Hour(tray, "00:00"), Minute(tray, "00:00", ":05")], Checked(tray));
        });
    }

    [Fact]
    public void The_tooltip_names_the_start_time_before_the_firmware()
    {
        Assert.Equal($"Speaker Buddy {AppVersion.Current}: connected on COM7, start 14:30 (notes), timer v0.1.0",
            TrayContext.Tooltip("COM7", "v0.1.0", "14:30 (notes)"));
        Assert.Equal($"Speaker Buddy {AppVersion.Current}: waiting for the timer, start 14:30 (tray)",
            TrayContext.Tooltip(null, null, "14:30 (tray)"));
    }

    // The cut at 127 characters takes the firmware version first, never the start time
    [Fact]
    public void The_tooltip_cut_hits_the_firmware_version_before_the_start_time()
    {
        // A port long enough that only 10 characters of a 40-character version fit, whatever the app version
        var fixedLength = $"Speaker Buddy {AppVersion.Current}: connected on , start 14:30 (notes), timer ".Length;
        var port = new string('P', 127 - fixedLength - 10);
        var text = TrayContext.Tooltip(port, new string('f', 40), "14:30 (notes)");

        Assert.Equal(127, text.Length);
        Assert.EndsWith(", timer " + new string('f', 10), text);
        Assert.StartsWith($"Speaker Buddy {AppVersion.Current}: connected on {port}, start 14:30 (notes), timer f", text);
    }

    [Fact]
    public void The_status_shows_the_tray_start_time_in_the_tooltip()
    {
        Sta.Run(() =>
        {
            using var tray = Tray();
            _runner!.SetStartTime(new TimeOnly(9, 5));

            tray.ShowStatus();

            Assert.Equal(TrayContext.Tooltip(null, null, "09:05 (tray)"), tray.NotifyIcon.Text);
        });
    }

    // Raises the protected event handlers as WinForms does when the menu or the cascade opens
    private static void Raise(object target, string method, EventArgs args) =>
        target.GetType().GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
            [args.GetType()])!.Invoke(target, [args]);

    [Fact]
    public void Opening_the_menu_rebuilds_the_cascade_from_the_current_hour()
    {
        Sta.Run(() =>
        {
            var now = new DateTime(2026, 1, 1, 22, 47, 0, DateTimeKind.Local);
            using var tray = Tray(now: () => now);

            now = now.AddMinutes(5);
            Raise(tray.NotifyIcon.ContextMenuStrip!, "OnOpening", new System.ComponentModel.CancelEventArgs());

            Assert.Equal([":55"], Texts(Hour(tray, "22:00").DropDownItems.Cast<ToolStripItem>()));
        });
    }

    // The root menu can stay open across a 5-minute step; opening the cascade rebuilds it again
    [Fact]
    public void Opening_the_cascade_rebuilds_it_from_the_current_hour()
    {
        Sta.Run(() =>
        {
            var now = new DateTime(2026, 1, 1, 22, 47, 0, DateTimeKind.Local);
            using var tray = Tray(now: () => now);

            now = now.AddMinutes(10);
            Raise(tray.StartTimeMenu, "OnDropDownShow", EventArgs.Empty);

            Assert.Equal("23:00", tray.StartTimeMenu.DropDownItems[2].Text);
        });
    }

    [Fact]
    public void With_auto_start_off_the_start_time_item_is_disabled_and_the_tooltip_has_no_start()
    {
        Sta.Run(() =>
        {
            using var tray = Tray(now: At(22, 47), show: DeckStartingAt("23:30"), autoStart: false);
            Wait.Until(() => _runner!.NotesStartTime is not null, "the notes start time");

            Raise(tray.NotifyIcon.ContextMenuStrip!, "OnOpening", new System.ComponentModel.CancelEventArgs());
            Raise(tray.StartTimeMenu, "OnDropDownShow", EventArgs.Empty);
            tray.ShowStatus();

            Assert.Equal("Start time (auto-start off)", tray.StartTimeMenu.Text);
            Assert.False(tray.StartTimeMenu.Enabled);
            Assert.Empty(tray.StartTimeMenu.DropDownItems);
            Assert.Equal(TrayContext.Tooltip(null, null), tray.NotifyIcon.Text);
            Assert.False(_runner!.AutoStartEnabled);
        });
    }
}
