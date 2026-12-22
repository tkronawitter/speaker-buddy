using System.Globalization;

namespace SpeakerBuddy.Core;

/// <summary>The followed slide show as the auto-start trigger sees it in one tick.</summary>
/// <param name="ShowNumber">Number of the show; a new show gets a new number.</param>
/// <param name="PresentationKey">Identifies the presentation; compared for equality only.</param>
/// <param name="SlideIndex">Current slide, or null if unknown.</param>
/// <param name="FirstVisibleSlideIndex">The first slide of the deck that is not hidden.</param>
/// <param name="Stale">True if the PowerPoint data is stale in this tick.</param>
/// <param name="NotesStart">The deck's <c>## session start</c>, or null if it has none.</param>
public sealed record AutoStartShow(
    int ShowNumber, string PresentationKey, int? SlideIndex, int FirstVisibleSlideIndex, bool Stale,
    SessionStart? NotesStart);

/// <summary>Everything the auto-start trigger needs for one tick.</summary>
/// <param name="Monotonic">Monotonic clock; drives the due window, resends and the latch timeout.</param>
/// <param name="LocalNow">Local wall time; drives the start time.</param>
/// <param name="Show">The followed show, or null if no show is followed.</param>
/// <param name="Status">The last status of the timer, or null while it is disconnected.</param>
/// <param name="TrayStartTime">Start time picked in the tray, or null.</param>
/// <param name="TrayGeneration">
/// Counter the tray increments on every Set or Clear, also when the same value is set again. A change
/// clears the latch and makes the start time count as newly known.
/// </param>
public sealed record AutoStartInput(
    TimeSpan Monotonic, DateTime LocalNow, AutoStartShow? Show, TimerStatusLine? Status, TimeOnly? TrayStartTime,
    int TrayGeneration = 0);

/// <summary>What one tick of the trigger asks for.</summary>
/// <param name="SendStart">True if a <see cref="StartLine"/> goes out now.</param>
/// <param name="LogLines">Lines for the log, usually none.</param>
/// <param name="Trigger">With <paramref name="SendStart"/>: what made the start due ("time" or "slide change").</param>
/// <param name="Window">With <paramref name="SendStart"/>: the due window, counted from 1, so the caller logs one write per window.</param>
public sealed record AutoStartResult(bool SendStart, IReadOnlyList<string> LogLines, string? Trigger = null, int Window = 0);

/// <summary>
/// Decides when the laptop asks the timer to start its clock (#72): at the start time of day (tray
/// value, else the notes value), or, with no start time or a missed one, on the first change away
/// from the deck's first visible slide. Only a timer at 0, stopped and reporting <c>auto:true</c> is
/// asked, and never after a clock ran while a show was followed, in any presentation, until 30 min
/// pass without a followed show and without a running clock, or the tray changes (the latch, #120:
/// a Save As in a demo break must not make a running talk look new). Pure logic with a single
/// entry point: the caller passes both clocks and all inputs to <see cref="Tick"/>; nothing here
/// reads a clock, does I/O or starts a thread. Not thread-safe; the caller ticks it from one place.
/// </summary>
public sealed class AutoStart
{
    /// <summary>How long after the start time it may still fire.</summary>
    public static readonly TimeSpan LateLimit = TimeSpan.FromSeconds(60);

    /// <summary>How long a due start is retried.</summary>
    public static readonly TimeSpan DueWindow = TimeSpan.FromSeconds(10);

    /// <summary>Gap between two start lines within the due window.</summary>
    public static readonly TimeSpan ResendInterval = TimeSpan.FromSeconds(1);

    /// <summary>Time without a followed show and without a running clock after which the latch is cleared.</summary>
    public static readonly TimeSpan LatchTimeout = TimeSpan.FromMinutes(30);

    /// <summary>
    /// A start time less than this behind the wall clock counts as past, anything further behind
    /// as the next occurrence ahead (a time of day is both, every day).
    /// </summary>
    public static readonly TimeSpan PastHorizon = TimeSpan.FromHours(12);

    private const string Time = "time";
    private const string SlideChange = "slide change";
    private const string NoTimer = "no timer connected";
    private const string ClockUsed = "clock already used";
    private const string Latched = "clock already used since the last 30 min without a show";

    private enum TimeState
    {
        Waiting,
        Done,
        Missed,
    }

    private sealed class Window(TimeSpan openedAt, int showNumber, string trigger, string? startTime)
    {
        // Counted per trigger when the window opens, so the caller logs one write per window
        public int Number { get; set; }
        public TimeSpan OpenedAt { get; } = openedAt;
        public int ShowNumber { get; } = showNumber;
        public string Trigger { get; } = trigger;
        public string? StartTime { get; } = startTime;
        public TimeSpan? LastSentAt { get; set; }
        public bool ReasonLogged { get; set; }

        // True while every evaluated tick of the window found no timer connected
        public bool OnlyNoTimer { get; set; } = true;
    }

    private readonly bool _enabled;
    // One latch for every presentation (#120); set by a running clock once a show was followed
    private bool _latched;

    private bool _offLogged;
    private bool _autoKnown;
    private bool? _lastAuto;
    private TimeSpan? _noShowSince;
    private int _trayGeneration;
    private TimeOnly? _lastTray;
    private string? _lastKey;
    private string? _laptopStartedKey;

    // True from a laptop start answered by a running clock until a status shows the clock stopped,
    // the only sign of a touch the laptop can see (a tap pauses)
    private bool _laptopClockRunning;
    private bool _hadShow;

    // Per show
    private int? _showNumber;
    private bool _announce;
    private bool? _armed;
    private bool _slideFired;
    private bool _suppressLogged;
    private int? _previousSlide;
    private int _firstVisible;

    // Per effective start time within the show
    private TimeOnly? _startTime;
    private string? _startSource;
    private bool _startKnownAgain;
    private TimeState _timeState;
    private DateTime? _previousLocal;

    private Window? _window;
    private int _windows;

    /// <param name="enabled">False is the <c>--no-auto-start</c> kill switch: nothing is ever sent.</param>
    public AutoStart(bool enabled = true)
    {
        _enabled = enabled;
    }

    // For the tray's status texts: what the last tick left, no decision is made here

    /// <summary>True while a clock already used keeps the laptop from starting it (the latch).</summary>
    public bool IsLatched => _latched;

    /// <summary>True if the start time passed unused in the followed show.</summary>
    public bool IsStartMissed => _hadShow && _timeState == TimeState.Missed;

    /// <summary>
    /// True if neither the start time nor a slide change can start the clock any more in the followed
    /// show; false while a due start is still being sent.
    /// </summary>
    public bool IsShowSpent =>
        _hadShow && _window?.ShowNumber != _showNumber
        && (_timeState == TimeState.Done || (SlideRule && _armed == false));

    /// <summary>
    /// True if the last occurrence of <paramref name="time"/> is too long ago to fire and not so long
    /// ago that the next one counts.
    /// </summary>
    public static bool IsPast(DateTime now, TimeOnly time)
    {
        var age = Age(now, time);
        return age >= LateLimit && age < PastHorizon;
    }

    // The slide rule counts without a start time or once it was missed
    private bool SlideRule => _startTime is null || _timeState == TimeState.Missed;

    public AutoStartResult Tick(AutoStartInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (!_enabled)
        {
            if (_offLogged)
            {
                return new AutoStartResult(false, []);
            }

            _offLogged = true;
            return new AutoStartResult(false, ["auto-start off (--no-auto-start)"]);
        }

        var log = new List<string>();
        var now = input.Monotonic;
        var status = input.Status;
        var show = input.Show;
        // Only a running clock latches; a paused leftover time does not (user decision, option B)
        var running = status is { Run: true };

        LogAutoChange(status, log);

        // A Clear with no tray value before or after changes nothing; a jump of more than one is a
        // Set and a Clear between two ticks, a real change
        var trayChanged = input.TrayGeneration != _trayGeneration;
        var trayNoOp = _lastTray is null && input.TrayStartTime is null
            && unchecked(input.TrayGeneration - _trayGeneration) == 1;
        _trayGeneration = input.TrayGeneration;
        _lastTray = input.TrayStartTime;
        if (trayChanged && !trayNoOp)
        {
            _startKnownAgain = true;
            if (_latched)
            {
                _latched = false;
                log.Add("auto-start latch cleared from the tray");
            }
        }

        if (show is not null)
        {
            if (show.ShowNumber != _showNumber)
            {
                NewShow(show);
            }
            else if (_lastKey is { } previousKey && previousKey != show.PresentationKey)
            {
                // A Save As or AutoSave renames the presentation within the show: the record of a
                // laptop start follows it
                if (_laptopStartedKey == previousKey)
                {
                    _laptopStartedKey = show.PresentationKey;
                }
            }

            _lastKey = show.PresentationKey;
        }

        // A send answered by a running clock, checked before the latch and also while no show is
        // followed (Esc right after the start). A tap in between cannot be told apart
        if (_window is { LastSentAt: not null } sent && status is { Run: true })
        {
            log.Add($"timer running after start sent ({sent.Trigger})");
            _laptopStartedKey = _lastKey;
            _laptopClockRunning = true;
            _window = null;
        }

        // A stopped clock (pause or reset) ends the record of the laptop start: the next run comes
        // from a tap or a new start, so the reason line must not credit the laptop for it
        if (status is { Run: false })
        {
            _laptopClockRunning = false;
            _laptopStartedKey = null;
        }

        // Plan S6: a show ended while the laptop-started clock runs untouched, so a click-through
        // backstage is visible in the log
        if (_hadShow && show is null && running && _laptopClockRunning)
        {
            log.Add("slide show ended, clock still running from the laptop start");
        }

        _hadShow = show is not null;

        if (running && _lastKey is not null && !_latched)
        {
            _latched = true;
            log.Add("clock running, no laptop start until 30 min without a show or a tray change");
        }

        UpdateLatchTimeout(show is null && !running, now, log);

        var slideChange = show is not null && TrackSlide(show);
        if (show is null)
        {
            _previousSlide = null;
        }

        if (_window is { } open && now - open.OpenedAt >= DueWindow)
        {
            ExpireWindow(log);
        }

        if (show is null)
        {
            // Nothing is due and nothing is sent without a followed show; an open window waits
            return new AutoStartResult(false, log);
        }

        if (DetectDue(input, show, slideChange, log) is { } due)
        {
            if (_window is null)
            {
                due.Number = ++_windows;
                _window = due;
            }
            else if (_window.ShowNumber != show.ShowNumber)
            {
                // A new show right after a send: keep the send state, so neither a "did not start"
                // line nor a second send within the resend interval follows
                due.LastSentAt = _window.LastSentAt;
                due.Number = ++_windows;
                _window = due;
            }
        }

        if (_window is { } window && window.ShowNumber == show.ShowNumber)
        {
            var reason = Ineligible(status, show);
            if (reason != NoTimer)
            {
                window.OnlyNoTimer = false;
            }

            if (reason is not null)
            {
                if (window.LastSentAt is null && !window.ReasonLogged)
                {
                    window.ReasonLogged = true;
                    var prefix = window.StartTime is { } time ? $"start time {time} reached" : "first slide change";
                    log.Add(reason is ClockUsed && _laptopStartedKey == show.PresentationKey
                        ? $"{prefix}, clock already started by the laptop"
                        : $"{prefix}, clock not started by laptop: {reason}");
                }
            }
            else if (window.LastSentAt is not { } last || now - last >= ResendInterval)
            {
                window.LastSentAt = now;
                return new AutoStartResult(true, log, window.Trigger, window.Number);
            }
        }

        return new AutoStartResult(false, log);
    }

    private void LogAutoChange(TimerStatusLine? status, List<string> log)
    {
        if (status is null)
        {
            // The first status of the next connection is logged again
            _autoKnown = false;
            return;
        }

        if (_autoKnown && _lastAuto == status.AutoStart)
        {
            return;
        }

        _autoKnown = true;
        _lastAuto = status.AutoStart;
        log.Add(status.AutoStart switch
        {
            true => "timer auto-start true",
            false => "timer auto-start false",
            null => "timer firmware without auto-start, tap to start the clock",
        });
    }

    // The latch clears after LatchTimeout with no followed show and no running clock; a clock running
    // through a long demo keeps it
    private void UpdateLatchTimeout(bool idle, TimeSpan now, List<string> log)
    {
        if (!idle)
        {
            _noShowSince = null;
            return;
        }

        if (_noShowSince is not { } since)
        {
            _noShowSince = now;
        }
        else if (now - since >= LatchTimeout && _latched)
        {
            _latched = false;
            _laptopStartedKey = null;
            log.Add("auto-start latch cleared after 30 min without a show");
        }
    }

    private void NewShow(AutoStartShow show)
    {
        _showNumber = show.ShowNumber;
        _announce = true;
        _armed = null;
        _slideFired = false;
        _suppressLogged = false;
        _previousSlide = null;
        _startTime = null;
        _startSource = null;
        _startKnownAgain = false;
        _timeState = TimeState.Waiting;
        _previousLocal = null;
    }

    // Returns true on a change away from the first visible slide in a show that has not left it
    // before. Any fresh slide other than the first disarms the rule for the rest of the show,
    // whether the change was counted or not, so a change hidden by a stale gap, a lost poll or a
    // start time that was still ahead can never be followed by a start mid-talk
    private bool TrackSlide(AutoStartShow show)
    {
        _firstVisible = show.FirstVisibleSlideIndex;
        if (show.Stale || show.SlideIndex is not int slide)
        {
            _previousSlide = null;
            return false;
        }

        _armed ??= slide == show.FirstVisibleSlideIndex;
        var change = false;
        if (slide != show.FirstVisibleSlideIndex)
        {
            change = _armed == true && _previousSlide == show.FirstVisibleSlideIndex;
            _armed = false;
        }

        _previousSlide = slide;
        return change;
    }

    private Window? DetectDue(AutoStartInput input, AutoStartShow show, bool slideChange, List<string> log)
    {
        var (startTime, source) = input.TrayStartTime is { } tray
            ? ((TimeOnly?)tray, "tray")
            : show.NotesStart is { } notes ? (notes.Time, "notes") : ((TimeOnly?)null, "none");
        var announce = _announce;
        _announce = false;

        Window? due = null;
        if (announce || _startKnownAgain || startTime != _startTime || source != _startSource)
        {
            _startKnownAgain = false;
            if (announce)
            {
                log.Add(source switch
                {
                    "tray" => $"start time {Format(startTime!.Value)} from the tray",
                    "notes" => $"session start {Format(startTime!.Value)} from the notes on slide {show.NotesStart!.SlideIndex}",
                    _ => "no session start, the first slide change starts the clock",
                });
            }

            _startTime = startTime;
            _startSource = source;
            _timeState = TimeState.Waiting;
            if (startTime is { } known)
            {
                var age = Age(input.LocalNow, known);
                if (age < LateLimit)
                {
                    due = TimeDue(input, show, known, log);
                }
                else if (age < PastHorizon)
                {
                    _timeState = TimeState.Missed;
                    log.Add($"start time {Format(known)} already past{(announce ? " when the show started" : string.Empty)}{Promise()}");
                }
            }
        }
        else if (_startTime is { } waiting && _timeState == TimeState.Waiting && _previousLocal is { } previous)
        {
            var occurrence = input.LocalNow - Age(input.LocalNow, waiting);
            if (previous < occurrence)
            {
                if (input.LocalNow - occurrence < LateLimit)
                {
                    due = TimeDue(input, show, waiting, log);
                }
                else
                {
                    _timeState = TimeState.Missed;
                    log.Add($"start time {Format(waiting)} missed by a gap between two checks{Promise()}");
                }
            }
        }

        _previousLocal = input.LocalNow;

        var slideRule = SlideRule;
        // The counted change of this tick disarms the rule too, but is no suppression
        if (slideRule && _armed == false && !_slideFired && !slideChange && !_suppressLogged)
        {
            _suppressLogged = true;
            log.Add("no clock start on a slide change in this show: not on the first visible slide");
        }

        if (due is null && slideRule && slideChange)
        {
            _slideFired = true;
            due = new Window(input.Monotonic, show.ShowNumber, SlideChange, null);
        }

        return due;
    }

    private Window TimeDue(AutoStartInput input, AutoStartShow show, TimeOnly time, List<string> log)
    {
        _timeState = TimeState.Done;
        if (show.Stale)
        {
            log.Add("start due while PowerPoint data was stale");
        }

        return new Window(input.Monotonic, show.ShowNumber, Time, Format(time));
    }

    // The slide rule is only promised while the show is on its first visible slide and armed
    private string Promise() =>
        _armed == true && _previousSlide == _firstVisible ? ", the first slide change starts the clock" : string.Empty;

    private string? Ineligible(TimerStatusLine? status, AutoStartShow show) => status switch
    {
        null => NoTimer,
        { AutoStart: null } => "timer firmware without auto-start",
        { Seconds: > 0 } or { Run: true } or { AutoStart: false } => ClockUsed,
        _ when _latched => Latched,
        _ => null,
    };

    private void ExpireWindow(List<string> log)
    {
        var window = _window!;
        _window = null;
        if (window.LastSentAt is not null)
        {
            log.Add($"start sent ({window.Trigger}), timer did not start");
            return;
        }

        // A start time that found no timer for its whole window counts as missed (decision 2)
        if (window.Trigger == Time && window.OnlyNoTimer && window.ShowNumber == _showNumber
            && _timeState == TimeState.Done)
        {
            _timeState = TimeState.Missed;
            log.Add($"start time {window.StartTime} reached with no timer connected{Promise()}");
        }
    }

    // Time since the latest occurrence of the time of day at or before now, in [0, 24 h)
    private static TimeSpan Age(DateTime now, TimeOnly time)
    {
        var occurrence = now.Date + time.ToTimeSpan();
        if (occurrence > now)
        {
            occurrence = occurrence.AddDays(-1);
        }

        return now - occurrence;
    }

    private static string Format(TimeOnly time) => time.ToString("H:mm", CultureInfo.InvariantCulture);
}
