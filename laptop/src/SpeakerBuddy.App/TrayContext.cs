using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;

namespace SpeakerBuddy.App;

/// <summary>
/// Tray-only shell (plan step 37, A-03): a notification-area icon with "Start time", "Open log" and
/// "Stop and release port". No windows, balloons or toasts. The tooltip and the icon (logo in colour
/// or grey) show whether the timer is connected. "Start time" is a cascade of hours and 5-minute
/// steps, so a start time is picked without a window or text input (#72, decision 5).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class TrayContext : ApplicationContext
{
    private readonly TalkRunner _runner;
    private readonly Action<string> _log;
    private readonly Func<string> _logFile;
    private readonly Action<string> _openFile;
    private readonly Action _releaseGuard;
    private readonly NotifyIcon _icon;
    private readonly Icon _connectedIcon = LoadIcon("speaker-buddy.ico");
    private readonly Icon _waitingIcon = LoadIcon("speaker-buddy-waiting.ico");
    private readonly System.Windows.Forms.Timer _status;
    private readonly Func<DateTime> _now;
    private readonly ToolStripMenuItem _startTime = new("Start time");
    private readonly WaitHandle? _stopRequest;

    /// <summary>How many hours the start time cascade offers, from the current hour.</summary>
    internal const int StartTimeHours = 4;

    /// <param name="releaseGuard">Gives up the single-instance guard; runs first in "Stop".</param>
    /// <param name="stopRequest">Set from outside (<see cref="StopSignal"/>) to stop like "Stop"; null if not available.</param>
    public TrayContext(TalkRunner runner, FileLog log, Action releaseGuard, WaitHandle? stopRequest = null)
        : this(runner,
               log is null ? throw new ArgumentNullException(nameof(log)) : log.Write,
               () => log.CurrentFile,
               path => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }),
               releaseGuard,
               stopRequest: stopRequest)
    {
    }

    /// <param name="logFile">Returns the path of today's log file.</param>
    /// <param name="openFile">Opens a file in its associated program; the tests record the path.</param>
    /// <param name="now">Local wall time for the start time cascade; null uses the system clock.</param>
    internal TrayContext(TalkRunner runner, Action<string> log, Func<string> logFile, Action<string> openFile,
                         Action? releaseGuard = null, Func<DateTime>? now = null, WaitHandle? stopRequest = null)
    {
        _stopRequest = stopRequest;
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _logFile = logFile ?? throw new ArgumentNullException(nameof(logFile));
        _openFile = openFile ?? throw new ArgumentNullException(nameof(openFile));
        _releaseGuard = releaseGuard ?? (() => { });
        _now = now ?? (() => DateTime.Now);

        var menu = new ContextMenuStrip();
        menu.Items.Add(_startTime);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Open log", null, (_, _) => OpenLog());

        // Rebuilt each time the menu or the cascade opens, so the hours always start at the current
        // hour, also when the menu stays open across a 5-minute step
        menu.Opening += (_, _) => BuildStartTimeMenu();
        _startTime.DropDownOpening += (_, _) => BuildStartTimeMenu();
        BuildStartTimeMenu();
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Stop and release port", null, (_, _) => Stop());

        _icon = new NotifyIcon
        {
            Icon = _waitingIcon,
            Text = "Speaker Buddy",
            ContextMenuStrip = menu,
            Visible = true,
        };

        _status = new System.Windows.Forms.Timer { Interval = 1000 };
        _status.Tick += (_, _) =>
        {
            if (!CheckStopRequest())
            {
                ShowStatus();
            }
        };
        _status.Start();

        _runner.Start();
    }

    // The icon in the size the notification area uses at the current DPI
    internal static Icon LoadIcon(string name)
    {
        using var stream = typeof(TrayContext).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"embedded icon {name} is missing");
        return new Icon(stream, SystemInformation.SmallIconSize);
    }

    /// <summary>The notification-area icon with its menu, tooltip and visibility; for the tests.</summary>
    internal NotifyIcon NotifyIcon => _icon;

    /// <summary>True while the icon shows the logo in colour (timer connected).</summary>
    internal bool ShowsConnected => ReferenceEquals(_icon.Icon, _connectedIcon);

    /// <summary>The "Start time" cascade; for the tests.</summary>
    internal ToolStripMenuItem StartTimeMenu => _startTime;

    // The active start time as the trigger takes it: the tray value, else the notes value; none
    // with --no-auto-start. Before F5 the notes value is the one of the deck open in front (#136);
    // the trigger takes it once that deck's show runs
    private (TimeOnly Time, string Source)? ActiveStart() =>
        !_runner.AutoStartEnabled ? null
        : _runner.StartTime is { } tray ? (tray, "tray")
        : _runner.NotesStartTime is { } notes ? (notes, "notes")
        : null;

    private static string Format(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    // The cascade: the active value (disabled), the next hours with the minutes still ahead in
    // 5-minute steps, and Clear. The active value is checked wherever it is offered, from the notes or
    // the tray; a value off the 5-minute grid or outside the offered hours checks nothing. The current
    // minute counts as past: picking it would start the clock at once as a start time known late.
    // An hour with no minute left (from :56) is skipped, so the list still offers StartTimeHours hours
    internal void BuildStartTimeMenu()
    {
        var items = _startTime.DropDownItems;
        var old = items.Cast<ToolStripItem>().ToList();
        items.Clear();
        foreach (var item in old)
        {
            item.Dispose();
        }

        // With --no-auto-start nothing in the tray can set a start time
        if (!_runner.AutoStartEnabled)
        {
            _startTime.Text = "Start time (auto-start off)";
            _startTime.Enabled = false;
            return;
        }

        var active = ActiveStart();
        var activeText = active is { } a ? $"Active: {Format(a.Time)} ({a.Source})" : "Active: none (first slide change)";
        items.Add(new ToolStripMenuItem(activeText) { Enabled = false });
        items.Add(new ToolStripSeparator());

        var now = _now();
        var hour = now.Hour;
        var firstMinute = now.Minute + 1;
        if (firstMinute > 55)
        {
            hour = (hour + 1) % 24;
            firstMinute = 0;
        }

        for (var i = 0; i < StartTimeHours; i++)
        {
            var h = (hour + i) % 24;
            var hourItem = new ToolStripMenuItem(Format(new TimeOnly(h, 0)));
            var from = i == 0 ? (firstMinute + 4) / 5 * 5 : 0;
            for (var m = from; m < 60; m += 5)
            {
                var time = new TimeOnly(h, m);
                var minuteItem = new ToolStripMenuItem($":{m:00}") { Checked = active?.Time == time };
                minuteItem.Click += (_, _) => _runner.SetStartTime(time);
                hourItem.DropDownItems.Add(minuteItem);
                hourItem.Checked |= minuteItem.Checked;
            }

            items.Add(hourItem);
        }

        items.Add(new ToolStripSeparator());
        var clear = new ToolStripMenuItem("Clear") { Enabled = _runner.StartTime is not null };
        clear.Click += (_, _) => _runner.SetStartTime(null);
        items.Add(clear);
    }

    // Runs once per second on the status timer; the tests call it directly
    internal void ShowStatus()
    {
        var icon = _runner.Port is null ? _waitingIcon : _connectedIcon;
        if (!ReferenceEquals(_icon.Icon, icon))
        {
            _icon.Icon = icon;
        }

        var active = ActiveStart();
        _icon.Text = Tooltip(_runner.Port, _runner.Firmware,
            active is { } a ? $"{Format(a.Time)} ({a.Source})" : null);
    }

    // NotifyIcon refuses texts over 127 characters; the versions are at most 40 each. The start time
    // goes before the firmware version, so a cut takes the version first
    internal static string Tooltip(string? port, string? firmware, string? start = null)
    {
        var startText = start is null ? string.Empty : $", start {start}";
        var text = port is null
            ? $"Speaker Buddy {AppVersion.Current}: waiting for the timer{startText}"
            : $"Speaker Buddy {AppVersion.Current}: connected on {port}{startText}"
              + (firmware is null ? string.Empty : $", timer {firmware}");
        return text.Length <= 127 ? text : text[..127];
    }

    private void OpenLog()
    {
        _log("log opened from the tray");
        try
        {
            _openFile(_logFile());
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            _log($"opening the log failed: {e.Message}");
        }
    }

    // Runs once per second on the status timer, so the installer's request (#52) stops the tray on
    // its own thread, the same way as the menu item; the tests call it directly
    internal bool CheckStopRequest()
    {
        if (_stopRequest is null || !_stopRequest.WaitOne(0))
        {
            return false;
        }

        _log("stop requested from outside (installer or uninstaller)");
        Stop();
        return true;
    }

    // The guard goes first: the teardown can take about 4 s (PowerPoint poll, serial close), and a
    // start in that time waits for the guard instead of exiting as "already running" (#74). The
    // new instance retries the port until this one released it.
    private void Stop()
    {
        try
        {
            _releaseGuard();
        }
        catch (Exception e) when (e is ApplicationException or ObjectDisposedException)
        {
            _log($"releasing the single-instance guard failed: {e.GetType().Name} {e.Message}");
        }

        _status.Stop();
        _runner.Dispose();
        _icon.Visible = false;
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _status.Dispose();
            _icon.Dispose();
            _connectedIcon.Dispose();
            _waitingIcon.Dispose();
        }

        base.Dispose(disposing);
    }
}
