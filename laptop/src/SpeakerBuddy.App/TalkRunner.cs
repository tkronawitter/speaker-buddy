using System.Diagnostics;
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
    private static readonly TimeSpan SlowPoll = TimeSpan.FromSeconds(1);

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

    /// <param name="rehearsal">Writes the rehearsal CSV next to the log (option --rehearsal).</param>
    public TalkRunner(int? lengthArgument, string? fixedPort, FileLog log, bool rehearsal = false)
        : this(lengthArgument, log is null ? throw new ArgumentNullException(nameof(log)) : log.Write,
               fixedPort, null, null, rehearsal ? new RehearsalLog(log.Directory, log.Write) : null)
    {
    }

    /// <param name="poll">Reads the show; null polls PowerPoint.</param>
    /// <param name="link">The connection to the timer; null opens the serial link.</param>
    /// <param name="rehearsal">Receives a row per slide change; null writes no rehearsal log.</param>
    /// <param name="clock">Monotonic time for the poll thread; null uses the runner's stopwatch.</param>
    internal TalkRunner(int? lengthArgument, Action<string> log, string? fixedPort = null,
                        Func<PollResult>? poll = null, ITimerLink? link = null, RehearsalLog? rehearsal = null,
                        Func<TimeSpan>? clock = null)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _now = clock ?? (() => _clock.Elapsed);
        _rehearsal = rehearsal;
        _controller = new TalkController(lengthArgument, ColorScheme.Default);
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
        _port = null;
        _previousStatus = null;
        Volatile.Write(ref _timer, null);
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
        var started = Stopwatch.GetTimestamp();
        lock (_pollLock)
        {
            _pollStartedAt = _now();
        }

        try
        {
            var poll = _poll();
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

        var took = Stopwatch.GetElapsedTime(started);
        if (took >= SlowPoll)
        {
            _log($"PowerPoint poll took {(int)took.TotalMilliseconds} ms");
        }
    }

    /// <summary>One tick of the talk thread; the tests call it directly.</summary>
    /// <param name="now">Monotonic time since start; every interval is measured on it.</param>
    /// <param name="localWall">Local wall-clock time, only for the rehearsal row.</param>
    internal void Tick(TimeSpan now, DateTime localWall)
    {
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
            }

            LogHangingCall(now, pollStartedAt);
            var stale = _lastShow is not null && lastOkAt is { } okAt && now - okAt > StaleAfter;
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
        }
        catch (Exception e)
        {
            // The timer keeps counting on its own; one failed tick must never end the program mid-talk
            _log($"tick failed and was skipped: {e.GetType().Name} {e.Message}");
        }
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
