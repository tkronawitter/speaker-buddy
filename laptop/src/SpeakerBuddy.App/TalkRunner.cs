using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using SpeakerBuddy.Core;

namespace SpeakerBuddy.App;

/// <summary>
/// Runs the talk (plan step 36): polls PowerPoint, feeds the timer's <c>t</c> and the slide into
/// <see cref="TalkController"/>, and sends the resulting lines over <see cref="SerialLink"/>.
/// Polls four times a second so a slide change reaches the timer quickly; a line goes out at least
/// once per second (L-05), also without a show and while PowerPoint is busy (keepalive).
/// PowerPoint is polled on a thread of its own: a COM call into a PowerPoint that is closing can
/// block for seconds, and the talk thread must keep sending meanwhile or the timer drops offline.
/// Every interval runs on a monotonic clock: a step of the wall clock (time sync, a manual change)
/// must never hold back the keepalive and make the timer show "disconnected" (#74).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class TalkRunner : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan PeriodicInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(2);

    // Without an Ok poll for this long the show data counts as stale and the timer goes neutral
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(5);

    private readonly Action<string> _log;
    private readonly ITimerLink _link;
    private readonly Func<PollResult> _poll;
    private readonly TalkController _controller;
    private readonly RehearsalLog? _rehearsal;
    private readonly RehearsalRecorder _recorder = new();
    private readonly object _controllerLock = new();

    // Held from building lines to sending them, by the talk thread's tick and by the link thread's
    // connect replay, so lines reach the wire in the order the controller produced them (#73).
    // Lock order: _sendLock, then _controllerLock, then the link's port lock.
    private readonly object _sendLock = new();
    private readonly object _pollLock = new();
    private readonly CancellationTokenSource _stop = new();
    private Thread? _thread;
    private Thread? _pollThread;
    private PollResult? _latestPoll;
    private TimerStatusLine? _timer;
    private string? _port;
    private string? _firmware;
    private EvaluationRule? _lastRule;
    private readonly Stopwatch _clock = new();
    private readonly Func<TimeSpan> _now;

    // Monotonic time of the last periodic line; null until the first one, so the first tick sends
    private TimeSpan? _lastPeriodic;
    private ShowState? _lastShow;
    private int _disposed;

    // Written by the poll thread under _pollLock: when the last Ok poll completed and when the poll
    // now in progress started (null between polls). A poll stuck in a COM call never turns Ok
    // false, so staleness is judged by the age of the last Ok poll (#74)
    private TimeSpan? _lastOkAt;
    private TimeSpan? _pollStartedAt;

    // Talk thread only: the last Ok poll of the current stale episode (null while fresh), and
    // whether the hanging-call line went out for the call in progress
    private TimeSpan? _staleSince;
    private bool _hangLogged;

    // Link thread only: the status before the current one, to see a reset arrive
    private TimerStatusLine? _previousStatus;

    // 1 while a reset arrived that no tick has evaluated yet; set by the link thread, taken by the talk thread
    private int _resetLatched;

    // Auto-start (#72). The trigger runs on the talk thread only; the tray hands over its start time
    // as one immutable object, so the UI thread never waits for a tick or a serial write. A tick
    // reads the object once, so the value and its generation always belong together
    private readonly Func<AutoStartInput, AutoStartResult> _autoStart;
    private readonly AutoStart _trigger;
    private readonly bool _autoStartEnabled;

    // Talk thread only: the trigger window whose start line was last logged as written
    private int _startLoggedWindow;
    private readonly LogRepeatFilter _autoStartFailures = new();
    private readonly object _trayLock = new();
    private TrayStart _tray = new(null, 0);

    // Brightness (#9): the tray hands over its pick as one object; the talk thread sends it until the
    // timer's status shows the value, and takes it away then. A lost timer takes it away too
    private static readonly TimeSpan BrightnessWindow = TimeSpan.FromSeconds(5);
    private BrightnessPick? _brightnessPick;

    // Talk thread only: the pick it is working on, since when, when its line was last tried, and
    // whether one went out
    private BrightnessPick? _brightnessSeen;
    private TimeSpan _brightnessSince;
    private TimeSpan? _brightnessTriedAt;
    private bool _brightnessSent;

    // Written by the talk thread, read by the tray: the deck's ## session start of the current show,
    // or without a show the one of the deck open in front (#136)
    private SessionStart? _notesStart;

    // Talk thread only: the open deck's session start from the last Ok poll without a show; kept
    // like _lastShow while PowerPoint is busy
    private SessionStart? _openDeckStart;

    // Talk thread only: whether the last tick ran on stale PowerPoint data
    private bool _stale;

    // Talk thread only: whether PowerPoint gave no Ok poll for StaleAfter, with or without a show
    private bool _notResponding;

    // Written by the link thread, read by the tray: whether a timer was connected and lost in this run
    private volatile bool _lostTimer;

    // Written by the talk thread at the end of a tick, read by the tray
    private TalkStatus? _status;
    private readonly LogRepeatFilter _statusFailures = new();

    // Poll thread only (Dispose reads them after the poll thread ended): the poll durations of the
    // followed show and whether a show is followed, for the summary line at its end (#76)
    private readonly PollTimings _showPolls = new();
    private bool _pollInShow;

    /// <param name="rehearsal">Writes the rehearsal CSV next to the log (option --rehearsal).</param>
    /// <param name="autoStart">False is the --no-auto-start switch: the laptop never starts the clock.</param>
    /// <param name="settings">Returns the current settings without waiting (#11); null uses the defaults.</param>
    public TalkRunner(int? lengthArgument, string? fixedPort, FileLog log, bool rehearsal = false, bool autoStart = true,
                      Func<TalkSettings>? settings = null)
        : this(lengthArgument, log is null ? throw new ArgumentNullException(nameof(log)) : log.Write,
               fixedPort, null, null, rehearsal ? new RehearsalLog(log.Directory, log.Write) : null,
               autoStart: autoStart, settings: settings)
    {
    }

    /// <param name="poll">Reads the show; null polls PowerPoint.</param>
    /// <param name="link">The connection to the timer; null opens the serial link.</param>
    /// <param name="rehearsal">Receives a row per slide change; null writes no rehearsal log.</param>
    /// <param name="clock">Monotonic time for the poll thread; null uses the runner's stopwatch.</param>
    /// <param name="autoStart">False is the --no-auto-start switch: the laptop never starts the clock.</param>
    /// <param name="trigger">The auto-start trigger's tick; null uses an <see cref="AutoStart"/> as set by <paramref name="autoStart"/>.</param>
    /// <param name="settings">Returns the current settings without waiting (#11); null uses the defaults.</param>
    internal TalkRunner(int? lengthArgument, Action<string> log, string? fixedPort = null,
                        Func<PollResult>? poll = null, ITimerLink? link = null, RehearsalLog? rehearsal = null,
                        Func<TimeSpan>? clock = null, bool autoStart = true,
                        Func<AutoStartInput, AutoStartResult>? trigger = null,
                        Func<TalkSettings>? settings = null)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _now = clock ?? (() => _clock.Elapsed);
        _rehearsal = rehearsal;
        _autoStartEnabled = autoStart;
        _trigger = new AutoStart(autoStart);
        _autoStart = trigger ?? _trigger.Tick;
        _controller = new TalkController(lengthArgument, settings ?? (() => TalkSettings.Default));
        _poll = poll ?? new PowerPointSource(_log).Poll;
        _link = link ?? new SerialLink(WindowsPortDiscovery.PortsFor(fixedPort), _log);
        _link.Connected += OnConnected;
        _link.Disconnected += OnDisconnected;
        _link.StatusReceived += OnStatus;
        _link.FirmwareReceived += OnFirmware;
    }

    /// <summary>Port of the connected timer, or null.</summary>
    public string? Port => _port;

    /// <summary>Firmware version the connected timer reported, or null until it did.</summary>
    public string? Firmware => _firmware;

    /// <summary>True once a connected timer was lost; <see cref="Port"/> says whether it is back.</summary>
    internal bool LostTimer => _lostTimer;

    /// <summary>What the last complete tick saw, for the tray's texts; null before the first one.</summary>
    internal TalkStatus? Status => Volatile.Read(ref _status);

    /// <summary>False when --no-auto-start switched the laptop start off.</summary>
    public bool AutoStartEnabled => _autoStartEnabled;

    /// <summary>The start time picked in the tray, or null.</summary>
    public TimeOnly? StartTime => Volatile.Read(ref _tray).Time;

    /// <summary>
    /// The <c>## session start</c> of the followed show's deck; without a show the one of the deck
    /// open in front (#136); else null.
    /// </summary>
    public TimeOnly? NotesStartTime => Volatile.Read(ref _notesStart)?.Time;

    /// <summary>Counts the tray's Set and Clear calls; for the tests.</summary>
    internal int TrayGeneration => Volatile.Read(ref _tray).Generation;

    /// <summary>
    /// Sets the start time from the tray, or clears it with null. Every call counts as a change, also
    /// when the same value is set again: the trigger then clears its latch and takes the time as
    /// newly known (#72). The next tick picks it up.
    /// </summary>
    public void SetStartTime(TimeOnly? time)
    {
        lock (_trayLock)
        {
            var current = Volatile.Read(ref _tray);
            Volatile.Write(ref _tray, new TrayStart(time, unchecked(current.Generation + 1)));
        }

        _log(time is { } value
            ? $"start time set to {value.ToString("H:mm", CultureInfo.InvariantCulture)} from the tray"
            : "start time cleared from the tray");
    }

    /// <summary>
    /// Sets the brightness of the timer's display from the tray, in percent (#9). The next tick sends it.
    /// </summary>
    public void SetBrightness(int percent)
    {
        Volatile.Write(ref _brightnessPick, new BrightnessPick(percent));
        _log($"brightness {percent}% picked in the tray");
    }

    public void Start()
    {
        _log($"started, speaker-buddy {AppVersion.Current}");
        _clock.Start();
        _link.Start();
        _pollThread = new Thread(RunPoll) { IsBackground = true, Name = "powerpoint" };
        _pollThread.Start();
        _thread = new Thread(Run) { IsBackground = true, Name = "talk" };
        _thread.Start();
    }

    /// <summary>
    /// Stops polling and sending and releases the serial port (the kill switch). Safe to call more
    /// than once: the tray's Stop and the <c>using</c> in Main both dispose.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stop.Cancel();
        var stopping = Stopwatch.StartNew();
        var talkEnded = _thread?.Join(StopTimeout) ?? true;
        _link.Dispose();
        var remaining = StopTimeout - stopping.Elapsed;
        var pollEnded = _pollThread?.Join(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero) ?? true;

        // A poll stuck in a PowerPoint call still waits on the token; it is a background thread
        // and dies with the process, so its token source is left to the finalizer instead
        if (talkEnded && pollEnded)
        {
            _stop.Dispose();
        }

        // A show still followed at the stop gets its summary; a poll thread that did not end may
        // still be counting, so its show goes without one
        if (pollEnded && _pollInShow)
        {
            LogShowPolls();
        }

        // A close given up after its timeout still holds the port until the driver lets go (L8)
        _log((_link.ReleasePending ? "stopped, port release pending" : "stopped, port released")
             + (talkEnded ? string.Empty : ", talk thread did not end in time")
             + (pollEnded ? string.Empty : ", PowerPoint poll did not end in time"));
    }

    private void OnConnected(string port)
    {
        _port = port;
        _log($"timer connected on {port}");
        lock (_sendLock)
        {
            IReadOnlyList<ProtocolLine> lines;
            lock (_controllerLock)
            {
                lines = _controller.OnConnected();
            }

            Send(lines);
        }
    }

    // Sends under _sendLock (held by the caller); a line that did not go out is reported back so a
    // lost L is sent again with the next tick
    private void Send(IReadOnlyList<ProtocolLine> lines)
    {
        foreach (var line in lines)
        {
            if (!_link.Send(line))
            {
                lock (_controllerLock)
                {
                    _controller.SendFailed(line);
                }
            }
        }
    }

    // Link thread. The talk thread reads only the latest status, four times a second, so a reset
    // ({0, run:false}) followed by a tap within one tick would never be seen there; the arrival of a
    // reset is latched here instead and consumed by the next tick (#74). The latch is set before
    // the status is published, so a tick that sees it also sees that status or a newer one.
    private void OnStatus(TimerStatusLine status)
    {
        if (status is { Seconds: 0, Run: false } && _previousStatus is not { Seconds: 0, Run: false })
        {
            Interlocked.Exchange(ref _resetLatched, 1);
        }

        _previousStatus = status;
        Volatile.Write(ref _timer, status);
    }

    private void OnFirmware(FirmwareLine firmware)
    {
        if (firmware.Version != _firmware)
        {
            _firmware = firmware.Version;
            _log($"timer firmware {firmware.Version}");
        }
    }

    private void OnDisconnected()
    {
        // Before the port, so the tray never takes a lost timer for one that was never there
        _lostTimer = true;
        _port = null;
        _previousStatus = null;
        Volatile.Write(ref _timer, null);
        Volatile.Write(ref _brightnessPick, null);
        _firmware = null;
        lock (_controllerLock)
        {
            _controller.OnDisconnected();
        }

        _log("timer disconnected");
    }

    private void Run()
    {
        while (!_stop.IsCancellationRequested)
        {
            Tick(_now(), DateTime.Now);
            _stop.Token.WaitHandle.WaitOne(PollInterval);
        }
    }

    private void RunPoll()
    {
        while (!_stop.IsCancellationRequested)
        {
            PollOnce();
            _stop.Token.WaitHandle.WaitOne(PollInterval);
        }
    }

    /// <summary>One PowerPoint poll of the poll thread; the tests call it directly.</summary>
    internal void PollOnce()
    {
        var started = _now();
        lock (_pollLock)
        {
            _pollStartedAt = started;
        }

        PollResult? result = null;
        try
        {
            var poll = _poll();
            result = poll;
            lock (_pollLock)
            {
                _latestPoll = poll;
                if (poll.Ok)
                {
                    _lastOkAt = _now();
                }
            }
        }
        catch (Exception e)
        {
            _log($"poll failed and was skipped: {e.GetType().Name} {e.Message}");
        }
        finally
        {
            lock (_pollLock)
            {
                _pollStartedAt = null;
            }
        }

        // Only a slow poll that succeeded gets its own line. A failed one already logged its failure
        // inside the poll, and one of StaleAfter or more the talk thread's "call hanging" line: a
        // second line per poll would alternate with those and keep the repeat filter from folding
        // either (#76). The show summary still counts every duration
        var took = _now() - started;
        if (result is { Ok: true } && took < StaleAfter && PollTimings.SlowBucket(took) is { } bucket)
        {
            _log($"PowerPoint poll slow: {bucket}");
        }

        CountShowPoll(result, took);
    }

    // Poll thread only. The poll that finds a new show also reads its notes (seconds over COM), so it
    // is left out: the timings are the polls while presenting. A failed poll keeps the show (busy
    // PowerPoint or the grace for a missing show) and counts as failed; only an Ok poll without a
    // show ends it
    private void CountShowPoll(PollResult? result, TimeSpan took)
    {
        if (result is { Show: not null })
        {
            if (_pollInShow)
            {
                _showPolls.Add(took, ok: true);
            }

            _pollInShow = true;
        }
        else if (result is { Ok: true })
        {
            if (_pollInShow)
            {
                LogShowPolls();
            }
        }
        else if (_pollInShow)
        {
            _showPolls.Add(took, ok: false);
        }
    }

    private void LogShowPolls()
    {
        if (_showPolls.Summary() is { } summary)
        {
            _log(summary);
        }

        _showPolls.Clear();
        _pollInShow = false;
    }

    /// <summary>One tick of the talk thread; the tests call it directly.</summary>
    /// <param name="now">Monotonic time since start; every interval is measured on it.</param>
    /// <param name="localWall">Local wall-clock time, for the rehearsal row and the auto-start time of day.</param>
    internal void Tick(TimeSpan now, DateTime localWall)
    {
        var complete = false;
        try
        {
            // The tick takes the latest poll and never waits for one. A busy or hanging PowerPoint
            // keeps the last good show, so the state line still goes out once per second and the
            // timer never sees the link as lost; after StaleAfter without an Ok poll the colours
            // stop and the timer shows neutral until PowerPoint answers again (#74)
            PollResult? poll;
            TimeSpan? lastOkAt;
            TimeSpan? pollStartedAt;
            lock (_pollLock)
            {
                poll = _latestPoll;
                lastOkAt = _lastOkAt;
                pollStartedAt = _pollStartedAt;
            }

            if (poll is { Ok: true } result)
            {
                _lastShow = result.Show;
                _openDeckStart = result.OpenDeckStart;
            }

            LogHangingCall(now, pollStartedAt);
            var stale = _lastShow is not null && lastOkAt is { } okAt && now - okAt > StaleAfter;
            _stale = stale;
            _notResponding = now - (lastOkAt ?? TimeSpan.Zero) > StaleAfter;
            LogStaleChange(stale, now, lastOkAt, localWall);

            var periodic = _lastPeriodic is not { } last || now - last >= PeriodicInterval;
            if (periodic)
            {
                _lastPeriodic = now;
            }

            // A latched reset is taken before the status is read (see OnStatus); while the data is
            // stale it stays latched for the first fresh tick
            var resetSeen = !stale && Interlocked.Exchange(ref _resetLatched, 0) == 1;

            // The link thread replaces the status at any time; one tick works on one status
            var timer = Volatile.Read(ref _timer);
            lock (_sendLock)
            {
                IReadOnlyList<ProtocolLine> lines;
                lock (_controllerLock)
                {
                    if (stale)
                    {
                        // No evaluation and no rehearsal row on data that may be seconds old
                        lines = _controller.TickStale(periodic);
                    }
                    else
                    {
                        lines = EvaluateTick(timer, periodic, resetSeen, localWall);
                    }
                }

                Send(lines);
            }

            complete = true;
        }
        catch (Exception e)
        {
            // The timer keeps counting on its own; one failed tick must never end the program mid-talk
            _log($"tick failed and was skipped: {e.GetType().Name} {e.Message}");
        }

        // After a failed tick the tray keeps the status of the one before
        if (TickAutoStart(now, localWall) is { } input && complete)
        {
            try
            {
                PublishStatus(input);
            }
            catch (Exception e)
            {
                // The talk goes on without fresh texts in the tray; filtered as in TickAutoStart
                foreach (var line in _statusFailures.Next(
                             $"tray status failed and was skipped: {e.GetType().Name} {e.Message}", DateTime.MinValue + now))
                {
                    _log(line);
                }
            }
        }

        TickBrightness(now);
    }

    // Last in the tick and in its own try/catch, so it never holds back or drops another line. Sent at
    // least once even if the timer already reports the value: an earlier pick may still be on its way
    // there, and the last line on the wire decides
    private void TickBrightness(TimeSpan now)
    {
        try
        {
            if (Volatile.Read(ref _brightnessPick) is not { } pick)
            {
                return;
            }

            if (!ReferenceEquals(pick, _brightnessSeen))
            {
                _brightnessSeen = pick;
                _brightnessSince = now;
                _brightnessTriedAt = null;
                _brightnessSent = false;
            }

            var reported = Volatile.Read(ref _timer)?.Brightness;
            if (_brightnessSent && reported == pick.Percent)
            {
                _log($"brightness {pick.Percent}% confirmed by the timer");
                Finish(pick);
            }
            else if (now - _brightnessSince >= BrightnessWindow)
            {
                _log($"brightness {pick.Percent}% not confirmed by the timer");
                Finish(pick);
            }
            else if (reported is not null
                     && (_brightnessTriedAt is not { } triedAt || now - triedAt >= PeriodicInterval))
            {
                // Once per second also after a failed write: each one can block for the write timeout
                _brightnessTriedAt = now;
                lock (_sendLock)
                {
                    _brightnessSent |= _link.Send(new BrightnessLine(pick.Percent));
                }
            }
        }
        catch (Exception e)
        {
            _log($"brightness failed and was dropped: {e.GetType().Name} {e.Message}");
            Finish(_brightnessSeen);
        }

        // Leaves a newer pick alone
        void Finish(BrightnessPick? pick) => Interlocked.CompareExchange(ref _brightnessPick, null, pick);
    }

    // Only values this tick already has: the tray's texts cost no PowerPoint call and no serial line
    private void PublishStatus(AutoStartInput input)
    {
        bool timeLost;
        bool paused;
        int marks;
        lock (_controllerLock)
        {
            timeLost = _controller.TimeLost;
            paused = _controller.PausedByRestore;
            marks = _controller.Marks?.Marks.Count ?? 0;
        }

        var show = input.Show is null
            ? _notResponding ? ShowPhase.NotResponding : ShowPhase.Waiting
            // First: after a lost time the colours stay off even when PowerPoint answers again
            : timeLost ? ShowPhase.TimeLost
            : _stale ? ShowPhase.Stale
            // A restored time that was then reset has nothing to go on from
            : paused && input.Status is { Seconds: > 0, Run: false } ? ShowPhase.Paused
            : ShowPhase.Following;
        Volatile.Write(ref _status, new TalkStatus(
            input.LocalNow, input.Status, show, marks,
            _autoStartEnabled, input.TrayStartTime, _notesStart?.Time,
            _trigger.IsLatched, _trigger.IsShowSpent, _trigger.IsStartMissed));
    }

    // The auto-start trigger, on every tick: also stale, without a show and while no timer is
    // connected, so a run=true seen only on such a tick still sets the latch (#72). It runs after the
    // tick's lines went out and in its own try/catch, so a fault here never drops the state keepalive
    // (rule 8); the start line is a send of its own, never appended to the tick's lines. Returns what
    // the trigger saw, or null if it failed
    private AutoStartInput? TickAutoStart(TimeSpan now, DateTime localWall)
    {
        try
        {
            var show = _lastShow;
            SessionStart? notesStart;
            lock (_controllerLock)
            {
                notesStart = show is null ? null : _controller.Marks?.SessionStart;
            }

            // The tray shows the open deck's value before the show; the trigger never sees it, so
            // nothing starts without a show (#136)
            Volatile.Write(ref _notesStart, show is null ? _openDeckStart : notesStart);
            var tray = Volatile.Read(ref _tray);
            var input = new AutoStartInput(
                now, localWall,
                show is null ? null : new AutoStartShow(
                    show.ShowNumber, show.PresentationName, show.SlideIndex, FirstVisibleSlide(show), _stale, notesStart),
                Volatile.Read(ref _timer), tray.Time, tray.Generation);

            var result = _autoStart(input);
            foreach (var line in result.LogLines)
            {
                _log(line);
            }

            if (result.SendStart)
            {
                bool written;
                lock (_sendLock)
                {
                    written = _link.Send(new StartLine());
                }

                // A start line that did not go out is sent again by the trigger within its window;
                // the first one written in a window is logged, every failed write too
                if (!written)
                {
                    _log($"start line not written: {(_port is null ? "no timer connected" : "write failed")}");
                }
                else if (result.Window != _startLoggedWindow)
                {
                    _startLoggedWindow = result.Window;
                    _log($"start line sent ({result.Trigger})");
                }
            }

            return input;
        }
        catch (Exception e)
        {
            // Monotonic time for the filter: a wall clock step must not let a flood through
            foreach (var line in _autoStartFailures.Next(
                         $"auto-start failed and was skipped: {e.GetType().Name} {e.Message}", DateTime.MinValue + now))
            {
                _log(line);
            }

            return null;
        }
    }

    // The first slide the show plays; a deck with every slide hidden counts from slide 1
    private static int FirstVisibleSlide(ShowState show)
    {
        var first = int.MaxValue;
        foreach (var slide in show.Slides)
        {
            if (!slide.Hidden && slide.SlideIndex < first)
            {
                first = slide.SlideIndex;
            }
        }

        return first == int.MaxValue ? 1 : first;
    }

    // The tray's start time and the count of its Set and Clear calls, handed over as one object
    private sealed record TrayStart(TimeOnly? Time, int Generation);

    // One pick in the brightness menu; compared by reference, so the same value picked again counts
    private sealed class BrightnessPick(int percent)
    {
        public int Percent { get; } = percent;
    }

    // The regular tick under _controllerLock: evaluate, log changes, write the rehearsal row
    private IReadOnlyList<ProtocolLine> EvaluateTick(TimerStatusLine? timer, bool periodic, bool resetSeen, DateTime localWall)
    {
        var marksBefore = _controller.Marks;
        var lines = _controller.Tick(_lastShow, timer, periodic, resetSeen);
        LogChanges(marksBefore, timer);
        if (_controller.TakeNotice() is { } notice)
        {
            _log(notice);
        }
        if (_rehearsal is not null
            && _recorder.Next(_lastShow, timer, _controller.LastEvaluation, _controller.Marks, localWall) is { } row)
        {
            _rehearsal.Write(row);
        }

        return lines;
    }

    // One line when a single PowerPoint call has been running for StaleAfter, once per call
    private void LogHangingCall(TimeSpan now, TimeSpan? pollStartedAt)
    {
        if (pollStartedAt is not { } started)
        {
            _hangLogged = false;
            return;
        }

        if (!_hangLogged && now - started >= StaleAfter)
        {
            _hangLogged = true;
            _log($"PowerPoint call hanging for {(int)(now - started).TotalSeconds} s");
        }
    }

    // One line when the data turns stale and one when it is fresh again
    private void LogStaleChange(bool stale, TimeSpan now, TimeSpan? lastOkAt, DateTime localWall)
    {
        if (stale && _staleSince is null)
        {
            _staleSince = lastOkAt;
            var since = localWall - (now - lastOkAt!.Value);
            _log($"PowerPoint data stale since {since:HH:mm:ss}, timer neutral");
        }
        else if (!stale && _staleSince is { } staleSince)
        {
            _staleSince = null;
            _log($"PowerPoint data back after {(int)(now - staleSince).TotalSeconds} s, colours on again");
        }
    }

    private void LogChanges(MarkSet? marksBefore, TimerStatusLine? timer)
    {
        var marks = _controller.Marks;
        if (marks is not null && !ReferenceEquals(marks, marksBefore))
        {
            _log($"{marks.Marks.Count} marks, highest {marks.HighestSeconds?.ToString() ?? "none"} s");
            foreach (var warning in marks.Warnings)
            {
                _log($"slide {warning.SlideIndex}: mark {warning.Seconds} s below {warning.PreviousSeconds} s, ignored");
            }

            if (_controller.Length is { } length)
            {
                _log($"talk length {length.Seconds?.ToString() ?? "unknown"} s from {length.Source}"
                           + (length.SlideIndex is int slide ? $" on slide {slide}" : string.Empty));
            }

            foreach (var extra in marks.ExtraSessionLengths)
            {
                _log($"slide {extra.SlideIndex}: second session length {extra.Seconds} s, ignored");
            }
        }

        var evaluation = _controller.LastEvaluation;
        if (evaluation?.Rule != _lastRule)
        {
            _lastRule = evaluation?.Rule;
            if (evaluation is not null)
            {
                _log($"t={timer?.Seconds} {evaluation.Rule} {evaluation.Color} d={evaluation.Deviation}");
            }
        }
    }
}
