using SpeakerBuddy.Core;

namespace SpeakerBuddy.App.Tests;

public sealed class TrayContextTests : IDisposable
{
    [Theory]
    [InlineData("speaker-buddy.ico")]
    [InlineData("speaker-buddy-waiting.ico")]
    public void Both_tray_icons_are_embedded_in_the_notification_area_size(string name)
    {
        using var icon = TrayContext.LoadIcon(name);

        Assert.Equal(SystemInformation.SmallIconSize, icon.Size);
    }

    // One frame per size of the notification area at 100, 125, 150, 175, 200, 225, 250 and 300 %, so
    // none is scaled
    [Theory]
    [InlineData("speaker-buddy.ico")]
    [InlineData("speaker-buddy-waiting.ico")]
    public void Both_tray_icons_have_a_frame_for_every_scaling(string name)
    {
        using var stream = typeof(TrayContext).Assembly.GetManifestResourceStream(name)!;
        using var reader = new BinaryReader(stream);
        reader.ReadBytes(4);
        var sizes = Enumerable.Range(0, reader.ReadUInt16()).Select(_ => (int)reader.ReadBytes(16)[0]).ToArray();

        // The directory stores 256 as 0
        Assert.Equal([16, 20, 24, 28, 32, 36, 40, 48, 0], sizes);
    }

    // Colour alone does not tell the states apart in greyscale. At 16 px 80 of the 256 pixels differ by
    // at least half the opacity; a quarter leaves room for small redraws
    [Fact]
    public void The_waiting_icon_differs_from_the_connected_icon_in_shape()
    {
        var different = AlphaMask("speaker-buddy.ico").Zip(AlphaMask("speaker-buddy-waiting.ico"))
            .Count(pair => Math.Abs(pair.First - pair.Second) >= 128);

        Assert.True(different >= 64, $"only {different} of 256 pixels differ");
    }

    private static byte[] AlphaMask(string name)
    {
        using var stream = typeof(TrayContext).Assembly.GetManifestResourceStream(name)!;
        using var icon = new Icon(stream, 16, 16);
        using var bitmap = icon.ToBitmap();
        return [.. from y in Enumerable.Range(0, 16) from x in Enumerable.Range(0, 16) select bitmap.GetPixel(x, y).A];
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

    // #74: a restart right after "Quit" must find the guard free, not wait for the teardown
    [Fact]
    public void Stop_releases_the_single_instance_guard_before_the_teardown()
    {
        Sta.Run(() =>
        {
            var linkDisposedAtRelease = -1;
            using var tray = Tray(releaseGuard: () => linkDisposedAtRelease = _link.DisposeCount);

            Item(tray, TrayContext.QuitText).PerformClick();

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

            Item(tray, TrayContext.QuitText).PerformClick();

            Assert.Contains("releasing the single-instance guard failed: ApplicationException not owned", _log.Lines);
            Assert.Equal(1, _link.DisposeCount);
        });
    }

    private static List<ToolStripItem> MenuItems(TrayContext tray) =>
        tray.NotifyIcon.ContextMenuStrip!.Items.Cast<ToolStripItem>().ToList();

    // A tick that ran after everything the test did before; the talk thread makes one every 250 ms
    private TalkStatus NextStatus(Func<TalkStatus, bool>? until = null)
    {
        var before = _runner!.Status;
        Wait.Until(() => _runner.Status is { } status && !ReferenceEquals(status, before) && until?.Invoke(status) != false,
            "the talk thread's status");
        return _runner.Status!;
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
                [
                    "Starting", "Waiting for the slide show", string.Empty, "Start time",
                    "Timer brightness (no timer connected)", string.Empty, "Open log", $"Speaker Buddy {AppVersion.Current}", "Quit (timer keeps counting, colours stop)",
                ],
                Texts(MenuItems(tray)));
            Assert.IsType<ToolStripSeparator>(MenuItems(tray)[2]);
            Assert.IsType<ToolStripSeparator>(MenuItems(tray)[5]);

            // The arrow keys skip a disabled item, so the information stays enabled and does nothing
            Assert.All(MenuItems(tray), item => Assert.True(item.Enabled));
            var logged = _log.Lines.Count(line => line.Contains("tray", StringComparison.Ordinal));
            foreach (var line in new[] { 0, 1, 7 })
            {
                MenuItems(tray)[line].PerformClick();
            }

            Assert.Equal(logged, _log.Lines.Count(line => line.Contains("tray", StringComparison.Ordinal)));
            Assert.Empty(_opened);
            Assert.Equal(0, _link.DisposeCount);
        });
    }

    // The status tick runs while the menu is open too: it sets texts, and the cascade the user is in
    // keeps its items
    [Fact]
    public void The_status_follows_the_timer_without_rebuilding_the_menu()
    {
        Sta.Run(() =>
        {
            using var tray = Tray(show: DeckStartingAt("23:30"), now: At(22, 47));
            var items = MenuItems(tray);
            var cascade = tray.StartTimeMenu.DropDownItems.Cast<ToolStripItem>().ToList();

            NextStatus(status => status.Show == ShowPhase.Following);
            tray.ShowStatus();
            Assert.False(tray.ShowsConnected);
            Assert.StartsWith("Speaker Buddy: waiting for the timer, check the USB cable, ", tray.NotifyIcon.Text, StringComparison.Ordinal);
            Assert.Equal("Waiting for the timer: check the USB cable", items[0].Text);
            Assert.Equal("Following the slide show: no time marks", items[1].Text);

            _link.RaiseConnected("COM7");
            _link.RaiseFirmware(new FirmwareLine("v0.1.0"));
            _link.RaiseStatus(new TimerStatusLine(5, true, false));
            NextStatus(status => status.Timer is not null);
            tray.ShowStatus();
            Assert.True(tray.ShowsConnected);
            Assert.Equal("Speaker Buddy: timer connected, following the slide show, no time marks", tray.NotifyIcon.Text);
            Assert.Equal("Timer connected", items[0].Text);
            Assert.Equal($"Speaker Buddy {AppVersion.Current}, timer v0.1.0 on COM7", items[7].Text);

            // A lost timer shows at once, without waiting for a tick
            _link.RaiseDisconnected();
            tray.ShowStatus();
            Assert.False(tray.ShowsConnected);
            Assert.Equal("Timer connection lost: check the USB cable", items[0].Text);
            Assert.Equal($"Speaker Buddy {AppVersion.Current}", items[7].Text);

            Assert.Equal(items, MenuItems(tray));
            Assert.Equal(cascade, tray.StartTimeMenu.DropDownItems.Cast<ToolStripItem>());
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
    public void A_log_that_cannot_be_opened_opens_its_folder(Exception failure)
    {
        Sta.Run(() =>
        {
            using var tray = Tray(path =>
            {
                _opened.Add(path);
                if (path == LogFile)
                {
                    throw failure;
                }
            });

            Item(tray, "Open log").PerformClick();

            Assert.Equal([LogFile, @"C:\logs"], _opened);
            Assert.Contains($"opening the log failed: {failure.Message}", _log.Lines);
            Assert.Equal("Open log", MenuItems(tray)[6].Text);
        });
    }

    [Fact]
    public void Without_file_and_folder_the_entry_names_the_folder_until_it_works_again()
    {
        Sta.Run(() =>
        {
            var broken = true;
            using var tray = Tray(_ =>
            {
                if (broken)
                {
                    throw new System.ComponentModel.Win32Exception(5, "Access is denied");
                }
            });
            var entry = MenuItems(tray)[6];

            entry.PerformClick();

            Assert.Equal(@"Log could not be opened: see C:\logs", entry.Text);
            Assert.Contains("opening the log failed: Access is denied", _log.Lines);
            Assert.Contains("opening the log folder failed: Access is denied", _log.Lines);

            broken = false;
            entry.PerformClick();

            Assert.Equal("Open log", entry.Text);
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

            Item(tray, TrayContext.QuitText).PerformClick();

            Assert.Equal(1, _link.DisposeCount);
            Assert.Contains("stopped, port released", _log.Lines);
            Assert.False(tray.NotifyIcon.Visible);
            Assert.True(ended);
        });
    }

    // Timer brightness (#9)

    private static List<ToolStripMenuItem> Steps(TrayContext tray)
    {
        tray.BuildBrightnessMenu();
        return tray.BrightnessMenu.DropDownItems.Cast<ToolStripMenuItem>().ToList();
    }

    [Fact]
    public void The_brightness_menu_says_why_there_is_nothing_to_pick()
    {
        Sta.Run(() =>
        {
            using var tray = Tray();
            Assert.Empty(Steps(tray));
            Assert.Equal("Timer brightness (no timer connected)", tray.BrightnessMenu.Text);

            _link.RaiseConnected("COM7");
            Assert.Equal(["Starting"], Texts([.. Steps(tray)]));
            Assert.Equal("Timer brightness", tray.BrightnessMenu.Text);

            // Firmware up to v0.3.0
            _link.RaiseStatus(new TimerStatusLine(0, false, true));
            NextStatus(status => status.Timer is not null);
            Assert.Empty(Steps(tray));
            Assert.Equal("Timer brightness (needs a timer firmware update)", tray.BrightnessMenu.Text);

            _link.RaiseDisconnected();
            Assert.Empty(Steps(tray));
            Assert.Equal("Timer brightness (no timer connected)", tray.BrightnessMenu.Text);
        });
    }

    [Fact]
    public void A_picked_brightness_is_sent_and_checked_only_once_the_timer_reports_it()
    {
        Sta.Run(() =>
        {
            using var tray = Tray();
            _link.RaiseConnected("COM7");
            _link.RaiseStatus(new TimerStatusLine(0, false, true, 80));
            NextStatus(status => status.Timer is not null);

            var steps = Steps(tray);
            Assert.Equal(["100%", "80% (default)", "60%", "45%", "30%"], Texts([.. steps]));
            Assert.Equal([false, true, false, false, false], steps.Select(step => step.Checked));

            steps[2].PerformClick();
            Wait.Until(() => _link.Sent.Contains(new BrightnessLine(60)), "the brightness line");
            Assert.Equal([false, true, false, false, false], Steps(tray).Select(step => step.Checked));

            _link.RaiseStatus(new TimerStatusLine(0, false, true, 60));
            NextStatus(status => status.Timer?.Brightness == 60);
            Assert.Equal([false, false, true, false, false], Steps(tray).Select(step => step.Checked));

            _link.RaiseStatus(new TimerStatusLine(0, false, true, 70));
            NextStatus(status => status.Timer?.Brightness == 70);
            Assert.DoesNotContain(Steps(tray), step => step.Checked);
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
            NextStatus();

            var items = Cascade(tray);

            Assert.Equal(
                [
                    "Clock starts at the first slide change", string.Empty, "22:00", "23:00", "00:00", "01:00",
                    string.Empty, "Clear start time",
                ],
                Texts(items));
            Assert.True(items[0].Enabled);
            Assert.IsType<ToolStripSeparator>(items[1]);
            Assert.IsType<ToolStripSeparator>(items[6]);
            Assert.False(items[7].Enabled);
            Assert.Equal([":50", ":55"], Texts(Hour(tray, "22:00").DropDownItems.Cast<ToolStripItem>()));
            Assert.Equal(
                [":00", ":05", ":10", ":15", ":20", ":25", ":30", ":35", ":40", ":45", ":50", ":55"],
                Texts(Hour(tray, "00:00").DropDownItems.Cast<ToolStripItem>()));
            Assert.Equal("00:05", Minute(tray, "00:00", ":05").AccessibleName);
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
            Assert.Equal([Hour(tray, "23:00"), Minute(tray, "23:00", ":15")], Checked(tray));
            Assert.Equal("Clear start time", items[^1].Text);
            Assert.True(items[^1].Enabled);

            items[^1].PerformClick();
            Cascade(tray);

            Assert.Null(_runner.StartTime);
            Assert.Contains("start time cleared from the tray", _log.Lines);
            Assert.Empty(Checked(tray));
        });
    }

    // The cascade stays open past a minute it offers; the click then keeps the old value
    [Fact]
    public void A_minute_that_passed_in_the_open_cascade_sets_nothing()
    {
        Sta.Run(() =>
        {
            var now = new DateTime(2026, 1, 1, 22, 47, 0, DateTimeKind.Local);
            using var tray = Tray(now: () => now);
            _runner!.SetStartTime(new TimeOnly(23, 30));
            Cascade(tray);

            now = new DateTime(2026, 1, 1, 22, 50, 0, DateTimeKind.Local);
            Minute(tray, "22:00", ":50").PerformClick();

            Assert.Equal(new TimeOnly(23, 30), _runner.StartTime);
            Assert.Equal(1, _runner.TrayGeneration);
            Assert.Single(_log.Lines, line => line == "start time 22:50 not set, it passed while the menu was open");

            Minute(tray, "22:00", ":55").PerformClick();
            Assert.Equal(new TimeOnly(22, 55), _runner.StartTime);
        });
    }

    // 00:05 in a cascade built at 22:47 is tomorrow: ahead at 23:59, passed at 00:05
    [Fact]
    public void An_hour_after_midnight_belongs_to_the_next_day()
    {
        Sta.Run(() =>
        {
            var now = new DateTime(2026, 1, 1, 22, 47, 0, DateTimeKind.Local);
            using var tray = Tray(now: () => now);
            Cascade(tray);

            now = new DateTime(2026, 1, 2, 0, 5, 0, DateTimeKind.Local);
            Minute(tray, "00:00", ":05").PerformClick();
            Assert.Null(_runner!.StartTime);

            now = new DateTime(2026, 1, 1, 23, 59, 0, DateTimeKind.Local);
            Minute(tray, "00:00", ":05").PerformClick();
            Assert.Equal(new TimeOnly(0, 5), _runner.StartTime);
        });
    }

    [Fact]
    public void A_clock_in_use_shows_in_the_cascade_instead_of_a_start()
    {
        Sta.Run(() =>
        {
            using var tray = Tray(now: At(22, 47));
            _link.RaiseConnected("COM7");
            _link.RaiseStatus(new TimerStatusLine(5, false, false));
            NextStatus(status => status.Timer is not null);

            Assert.Equal("Clock already started", Cascade(tray)[0].Text);

            // It may still run on the lost timer: a tap would pause it
            _link.RaiseDisconnected();
            Assert.Equal("Timer connection lost", Cascade(tray)[0].Text);
        });
    }

    [Fact]
    public void A_notes_value_on_the_grid_is_checked()
    {
        Sta.Run(() =>
        {
            using var tray = Tray(now: At(22, 47), show: DeckStartingAt("23:30"));
            Wait.Until(() => _runner!.NotesStartTime is not null, "the notes start time");

            var items = Cascade(tray);

            Assert.Equal([Hour(tray, "23:00"), Minute(tray, "23:00", ":30")], Checked(tray));
            Assert.False(items[^1].Enabled);
        });
    }

    [Fact]
    public void A_notes_value_off_the_grid_checks_nothing()
    {
        Sta.Run(() =>
        {
            using var tray = Tray(now: At(22, 47), show: DeckStartingAt("23:32"));
            Wait.Until(() => _runner!.NotesStartTime is not null, "the notes start time");

            Cascade(tray);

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

            Assert.Equal("Use the start time from the notes", items[^1].Text);
            Assert.True(items[^1].Enabled);
            Assert.Equal([Hour(tray, "00:00"), Minute(tray, "00:00", ":05")], Checked(tray));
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
    public void With_auto_start_off_the_start_time_item_says_so_and_has_no_cascade()
    {
        Sta.Run(() =>
        {
            using var tray = Tray(now: At(22, 47), show: DeckStartingAt("23:30"), autoStart: false);
            NextStatus(status => status.NotesStart is not null);

            Raise(tray.NotifyIcon.ContextMenuStrip!, "OnOpening", new System.ComponentModel.CancelEventArgs());
            Raise(tray.StartTimeMenu, "OnDropDownShow", EventArgs.Empty);
            tray.ShowStatus();

            Assert.Equal("Start time (auto-start off)", tray.StartTimeMenu.Text);
            Assert.True(tray.StartTimeMenu.Enabled);
            Assert.Empty(tray.StartTimeMenu.DropDownItems);
            Assert.Equal("Speaker Buddy: waiting for the timer, check the USB cable", tray.NotifyIcon.Text);
            Assert.False(_runner!.AutoStartEnabled);
        });
    }
}
