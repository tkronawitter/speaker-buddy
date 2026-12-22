using System.Diagnostics;
using System.Runtime.Versioning;
using SpeakerBuddy.Core;

namespace SpeakerBuddy.App;

/// <summary>
/// Tray-only shell (plan step 37, A-03): a notification-area icon with two status lines, "Start
/// time", "Timer brightness", "Open log", "Open settings", the versions and "Quit". No windows, balloons
/// or toasts. The icon (logo in colour or grey) shows whether the timer is connected; the tooltip and the
/// status lines say what the program does (<see cref="StatusText"/>). "Start time" is a cascade of hours and 5-minute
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

    // Information only, but enabled: the arrow keys skip a disabled item, and a screen reader with them
    private readonly ToolStripMenuItem _timerLine = new();
    private readonly ToolStripMenuItem _showLine = new();
    private readonly ToolStripMenuItem _versionLine = new();
    private readonly ToolStripMenuItem _startTime = new("Start time");
    private readonly ToolStripMenuItem _brightness = new();
    private readonly ToolStripMenuItem _openLog = new(OpenLogText);
    private readonly ToolStripMenuItem _openSettings = new();
    private readonly SettingsEntry? _settings;
    private readonly WaitHandle? _stopRequest;

    /// <summary>How many hours the start time cascade offers, from the current hour.</summary>
    internal const int StartTimeHours = 4;

    // Percent, brightest first; the timer accepts every value from Protocol.MinBrightness to MaxBrightness
    private static readonly int[] BrightnessSteps = [Protocol.MaxBrightness, Protocol.DefaultBrightness, 60, 45, Protocol.MinBrightness];

    internal const string OpenLogText = "Open log";
    internal const string QuitText = "Quit (timer keeps counting, colours stop)";

    /// <param name="releaseGuard">Gives up the single-instance guard; runs first in "Quit".</param>
    /// <param name="stopRequest">Set from outside (<see cref="StopSignal"/>) to stop like "Quit"; null if not available.</param>
    /// <param name="settings">Returns the state of the settings file without waiting (#11).</param>
    internal TrayContext(TalkRunner runner, FileLog log, Action releaseGuard, WaitHandle? stopRequest,
                         Func<SettingsSnapshot> settings)
        : this(runner,
               log is null ? throw new ArgumentNullException(nameof(log)) : log.Write,
               () => log.CurrentFile,
               OpenWithShell,
               releaseGuard,
               stopRequest: stopRequest,
               settings: new SettingsEntry(settings, OpenWithShell, log.Write))
    {
    }

    /// <param name="logFile">Returns the path of today's log file.</param>
    /// <param name="openFile">Opens a file in its associated program or a folder; the tests record the path.</param>
    /// <param name="now">Local wall time for the start time cascade; null uses the system clock.</param>
    /// <param name="settings">The "Open settings" entry; null leaves it out of the menu.</param>
    internal TrayContext(TalkRunner runner, Action<string> log, Func<string> logFile, Action<string> openFile,
                         Action? releaseGuard = null, Func<DateTime>? now = null, WaitHandle? stopRequest = null,
                         SettingsEntry? settings = null)
    {
        _stopRequest = stopRequest;
        _settings = settings;
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _logFile = logFile ?? throw new ArgumentNullException(nameof(logFile));
        _openFile = openFile ?? throw new ArgumentNullException(nameof(openFile));
        _releaseGuard = releaseGuard ?? (() => { });
        _now = now ?? (() => DateTime.Now);

        var menu = new ContextMenuStrip();
        _openLog.Click += (_, _) => OpenLog();
        menu.Items.AddRange(
            _timerLine, _showLine, new ToolStripSeparator(),
            _startTime, _brightness, new ToolStripSeparator(),
            _openLog, _versionLine, new ToolStripMenuItem(QuitText, null, (_, _) => Stop()));

        if (_settings is not null)
        {
            _openSettings.Click += (_, _) => _settings.Open();
            menu.Items.Insert(menu.Items.IndexOf(_openLog) + 1, _openSettings);
        }

        // Rebuilt each time the menu or the cascade opens, so the hours always start at the current
        // hour, also when the menu stays open across a 5-minute step
        menu.Opening += (_, _) =>
        {
            ShowStatus();
            BuildStartTimeMenu();
            BuildBrightnessMenu();
        };
        _startTime.DropDownOpening += (_, _) => BuildStartTimeMenu();
        _brightness.DropDownOpening += (_, _) => BuildBrightnessMenu();
        BuildStartTimeMenu();
        BuildBrightnessMenu();

        _icon = new NotifyIcon
        {
            Icon = _waitingIcon,
            Text = "Speaker Buddy",
            ContextMenuStrip = menu,
            Visible = true,
        };
        ShowStatus();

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

    private static void OpenWithShell(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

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

    /// <summary>The "Timer brightness" menu; for the tests.</summary>
    internal ToolStripMenuItem BrightnessMenu => _brightness;

    // The cascade: what starts the clock, four hours with the minutes still ahead in 5-minute steps,
    // and the way back to no tray value. Checked is the time the trigger takes, the tray value, else
    // the notes value (before F5 the open deck's, #136), if it is offered. The current minute counts
    // as past: picking it would start the clock at once as a start time known late. An hour with no
    // minute left (from :56) is skipped, so there are always StartTimeHours hours
    internal void BuildStartTimeMenu()
    {
        var items = _startTime.DropDownItems;
        Empty(items);

        // With --no-auto-start nothing in the tray can set a start time
        if (!_runner.AutoStartEnabled)
        {
            _startTime.Text = "Start time (auto-start off)";
            return;
        }

        var tray = _runner.StartTime;
        var notes = _runner.NotesStartTime;
        var active = tray ?? notes;
        items.Add(new ToolStripMenuItem(
            StatusText.CascadeLine(_runner.Status, _runner.Port is not null, _runner.LostTimer)));
        items.Add(new ToolStripSeparator());

        var now = _now();
        var firstHour = now.Date.AddHours(now.Hour);
        var firstMinute = now.Minute + 1;
        if (firstMinute > 55)
        {
            firstHour = firstHour.AddHours(1);
            firstMinute = 0;
        }

        for (var i = 0; i < StartTimeHours; i++)
        {
            var hour = firstHour.AddHours(i);
            var hourItem = new ToolStripMenuItem(StatusText.Format(TimeOnly.FromDateTime(hour)));
            var from = i == 0 ? (firstMinute + 4) / 5 * 5 : 0;
            for (var m = from; m < 60; m += 5)
            {
                var moment = hour.AddMinutes(m);
                var time = TimeOnly.FromDateTime(moment);
                var minuteItem = new ToolStripMenuItem($":{m:00}")
                {
                    Checked = active == time,
                    // ":05" alone says little when a screen reader reads it
                    AccessibleName = StatusText.Format(time),
                };
                minuteItem.Click += (_, _) => PickStartTime(moment);
                hourItem.DropDownItems.Add(minuteItem);
                hourItem.Checked |= minuteItem.Checked;
            }

            items.Add(hourItem);
        }

        items.Add(new ToolStripSeparator());
        var clear = new ToolStripMenuItem(
            tray is not null && notes is not null ? "Use the start time from the notes" : "Clear start time")
        {
            Enabled = tray is not null,
        };
        clear.Click += (_, _) => _runner.SetStartTime(null);
        items.Add(clear);
    }

    // The brightness steps (#9). Checked is what the timer reports, never the pick, so the menu does not
    // claim a change that did not happen; a value between the steps checks none
    internal void BuildBrightnessMenu()
    {
        var items = _brightness.DropDownItems;
        Empty(items);
        var connected = _runner.Port is not null;
        var status = _runner.Status;
        _brightness.Text = StatusText.BrightnessTitle(status, connected);
        if (!connected)
        {
            return;
        }

        if (status?.Timer is not { } timer)
        {
            items.Add(new ToolStripMenuItem(StatusText.Menu(StatusText.Starting)));
            return;
        }

        if (timer.Brightness is not { } current)
        {
            return;
        }

        foreach (var step in BrightnessSteps)
        {
            var item = new ToolStripMenuItem(StatusText.BrightnessStep(step)) { Checked = step == current };
            item.Click += (_, _) => _runner.SetBrightness(step);
            items.Add(item);
        }
    }

    private static void Empty(ToolStripItemCollection items)
    {
        var old = items.Cast<ToolStripItem>().ToList();
        items.Clear();
        foreach (var item in old)
        {
            item.Dispose();
        }
    }

    // The cascade can stay open past a minute it offers. Set then, that time would start the clock at
    // once or count as missed, so the click changes nothing
    private void PickStartTime(DateTime moment)
    {
        var time = TimeOnly.FromDateTime(moment);
        if (moment <= _now())
        {
            _log($"start time {StatusText.Format(time)} not set, it passed while the menu was open");
            return;
        }

        _runner.SetStartTime(time);
    }

    // Runs once per second on the status timer, also while the menu is open: it only sets texts and
    // leaves the cascade alone; the tests call it directly
    internal void ShowStatus()
    {
        // Read once, so icon, tooltip and menu agree
        var port = _runner.Port;
        var status = _runner.Status;
        var connected = port is not null;
        var lost = _runner.LostTimer;
        var icon = connected ? _connectedIcon : _waitingIcon;
        if (!ReferenceEquals(_icon.Icon, icon))
        {
            _icon.Icon = icon;
        }

        _icon.Text = StatusText.Tooltip(status, connected, lost);
        _timerLine.Text = StatusText.Menu(status is null ? StatusText.Starting : StatusText.Timer(connected, lost));
        _showLine.Text = StatusText.Menu(status is null ? StatusText.WaitingForShow : StatusText.Show(status, connected));
        _versionLine.Text = StatusText.Versions(AppVersion.Current, _runner.Firmware, port);
        if (_settings is not null)
        {
            _openSettings.Text = _settings.Text;
        }
    }

    // Today's file, else its folder, else the entry itself names the folder; never a dialog
    private void OpenLog()
    {
        _log("log opened from the tray");
        var file = _logFile();
        var folder = Path.GetDirectoryName(file)!;

        // A single & in a menu text is not shown, it marks the access key
        _openLog.Text = TryOpen(file, "the log") || TryOpen(folder, "the log folder")
            ? OpenLogText
            : $"Log could not be opened: see {folder.Replace("&", "&&", StringComparison.Ordinal)}";
    }

    private bool TryOpen(string path, string what)
    {
        try
        {
            _openFile(path);
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            _log($"opening {what} failed: {e.Message}");
            return false;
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
