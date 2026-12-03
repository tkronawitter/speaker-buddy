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

    // Monotonic time of the last periodic line; null until the first one, so the first tick sends
    private TimeSpan? _lastPeriodic;
    private ShowState? _lastShow;
    private int _disposed;

    /// <param name="rehearsal">Writes the rehearsal CSV next to the log (option --rehearsal).</param>
    public TalkRunner(int? lengthArgument, string? fixedPort, FileLog log, bool rehearsal = false)
        : this(lengthArgument, log is null ? throw new ArgumentNullException(nameof(log)) : log.Write,
               fixedPort, null, null, rehearsal ? new RehearsalLog(log.Directory, log.Write) : null)
    {
    }

    /// <param name="poll">Reads the show; null polls PowerPoint.</param>
    /// <param name="link">The connection to the timer; null opens the serial link.</param>
    /// <param name="rehearsal">Receives a row per slide change; null writes no rehearsal log.</param>
    internal TalkRunner(int? lengthArgument, Action<string> log, string? fixedPort = null,
                        Func<PollResult>? poll = null, ITimerLink? link = null, RehearsalLog? rehearsal = null)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _rehearsal = rehearsal;
        _controller = new TalkController(lengthArgument, ColorScheme.Default);
        _poll = poll ?? new PowerPointSource(_log).Poll;
        _link = link ?? new SerialLink(() => fixedPort ?? WindowsPortDiscovery.FindTimerPort(), _log);
        _link.Connected += OnConnected;
        _link.Disconnected += OnDisconnected;
        _link.StatusReceived += status => Volatile.Write(ref _timer, status);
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

        _log("stopped, port released"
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
            Tick(_clock.Elapsed, DateTime.Now);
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
        try
        {
            var poll = _poll();
            lock (_pollLock)
            {
                _latestPoll = poll;
            }
        }
        catch (Exception e)
        {
            _log($"poll failed and was skipped: {e.GetType().Name} {e.Message}");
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
            // timer never sees the link as lost
            PollResult? poll;
            lock (_pollLock)
            {
                poll = _latestPoll;
            }

            if (poll is { Ok: true } result)
            {
                _lastShow = result.Show;
            }

            var periodic = _lastPeriodic is not { } last || now - last >= PeriodicInterval;
            if (periodic)
            {
                _lastPeriodic = now;
            }

            // The link thread replaces the status at any time; one tick works on one status
            var timer = Volatile.Read(ref _timer);
            lock (_sendLock)
            {
                IReadOnlyList<ProtocolLine> lines;
                lock (_controllerLock)
                {
                    var marksBefore = _controller.Marks;
                    lines = _controller.Tick(_lastShow, timer, periodic);
                    LogChanges(marksBefore, timer);
                    if (_rehearsal is not null
                        && _recorder.Next(_lastShow, timer, _controller.LastEvaluation, _controller.Marks, localWall) is { } row)
                    {
                        _rehearsal.Write(row);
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
