namespace SpeakerBuddy.Core;

/// <summary>
/// A running slide show as read from PowerPoint in one tick.
/// </summary>
/// <param name="PresentationName">Full name of the presentation the program locked onto.</param>
/// <param name="SlideIndex">Current slide index in the deck (not the show position).</param>
/// <param name="Slides">Notes and hidden flags of all slides, read when the show started.</param>
/// <param name="ShowNumber">
/// Counts the shows the program locked onto. The name changes on Save As or the first AutoSave
/// while the show goes on (#87); only a new number is a new show.
/// </param>
public sealed record ShowState(string PresentationName, int SlideIndex, IReadOnlyList<SlideNotes> Slides, int ShowNumber);

/// <summary>
/// Turns slide show state and timer status into the lines for the timer (requirements L-03 to
/// L-05, L-07). The timer owns <c>t</c>; without a status line from it nothing is evaluated.
/// Pure logic, so it is tested without PowerPoint or a serial port.
/// </summary>
public sealed class TalkController
{
    private readonly int? _lengthArgument;
    private readonly Func<TalkSettings> _settings;

    // The settings of the current show, taken once in StartShow (#11): a change of the file never
    // reaches a running talk. Without a show only the neutral colour is used, which no file changes
    private ColorScheme _scheme;

    private int? _show;
    private MarkSet? _marks;
    private int _tolerance = TalkLength.MinimumToleranceSeconds;
    private Evaluator? _evaluator;
    private int? _length;

    // L as the timer last got it, and whether it must go out again. _length changes only in
    // StartShow and EndShow, so StartShow decides once whether the show's L is due; after that only
    // a failed send makes it due again (#138)
    private int? _sentLength;
    private bool _lengthDue;
    private int _lastT = -1;
    private bool _lastRun;
    private StateLine? _lastState;

    // Reconnect guards during a show (#74): what the timer showed at the disconnect, and the two
    // neutral modes the first status after the reconnect can start
    private const int TimeLossFloorSeconds = 60;
    private bool _awaitingFirstStatus;
    private bool _wasRunningAtDisconnect;
    private bool _timeLossArmed;
    private int _tBeforeDisconnect;
    private bool _timeLost;
    private bool _pausedByRestore;
    private string? _notice;

    /// <param name="lengthArgument">Talk length from the start argument, or null to take it from the marks.</param>
    public TalkController(int? lengthArgument, ColorScheme scheme)
        : this(lengthArgument, Fixed(scheme))
    {
    }

    /// <param name="lengthArgument">Talk length from the start argument, or null to take it from the marks.</param>
    /// <param name="settings">Returns the current settings; asked once per show start.</param>
    public TalkController(int? lengthArgument, Func<TalkSettings> settings)
    {
        if (lengthArgument is int argument)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(argument, nameof(lengthArgument));
        }

        _lengthArgument = lengthArgument;
        _length = lengthArgument;
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _scheme = ColorScheme.Default;
    }

    private static Func<TalkSettings> Fixed(ColorScheme scheme)
    {
        ArgumentNullException.ThrowIfNull(scheme);
        var settings = TalkSettings.Default with { Colors = scheme };
        return () => settings;
    }

    private StateLine NeutralState => new(_scheme.Neutral, null);

    /// <summary>Marks of the current show, for the log; null while no show runs.</summary>
    public MarkSet? Marks => _marks;

    /// <summary>Talk length of the current show and its source, for the log; null while no show runs.</summary>
    public ResolvedLength? Length { get; private set; }

    /// <summary>The evaluation of the last tick, for the log; null if nothing was evaluated.</summary>
    public Evaluation? LastEvaluation { get; private set; }

    /// <summary>True while the colours stay off until the show ends, because the timer lost its time; for the tray.</summary>
    public bool TimeLost => _timeLost;

    /// <summary>True from a clock restored paused until it runs again; for the tray.</summary>
    public bool PausedByRestore => _pausedByRestore;

    /// <summary>
    /// Lines to send right after the timer connected: <c>L</c>, as null when unknown so the timer
    /// drops an <c>L</c> left from an earlier talk, and the last state, so a reconnected timer is
    /// current at once.
    /// </summary>
    public IReadOnlyList<ProtocolLine> OnConnected()
    {
        var lines = new List<ProtocolLine> { new LengthLine(_length) };
        _sentLength = _length;
        _lengthDue = false;

        if (_lastState is not null)
        {
            lines.Add(_lastState);
        }

        return lines;
    }

    /// <summary>
    /// A line from <see cref="Tick"/> or <see cref="OnConnected"/> did not reach the timer. A lost
    /// <c>L</c> is sent again with the next tick until a send succeeds, or the talk would run without
    /// overtime (#74). Other lines need no retry: the state goes out every second anyway, and a lost
    /// end line is healed by the neutral state, which is the same black.
    /// </summary>
    public void SendFailed(ProtocolLine line)
    {
        if (line is LengthLine)
        {
            _lengthDue = true;
        }
    }

    /// <summary>
    /// The timer is gone: forget its last <c>t</c>, so nothing measured before the cable was pulled
    /// counts against the first status after the reconnect. During a show the first status after
    /// the reconnect is checked against what the timer showed now (#74, see <see cref="Tick"/>).
    /// </summary>
    public void OnDisconnected()
    {
        if (_show is not null && _lastT >= 0)
        {
            _awaitingFirstStatus = true;
            _wasRunningAtDisconnect = _lastRun;
            _tBeforeDisconnect = _lastT;

            // Only a talk under way can lose its time: running, past the first minute and past a
            // mark, so a test tap on the title slide and an unplug during setup never trigger it
            _timeLossArmed = _lastRun && _lastT >= TimeLossFloorSeconds && _evaluator?.ReachedAnyMark == true;
        }

        _lastT = -1;
    }

    /// <summary>A note for the log about the last tick, taken once; null if there is none.</summary>
    public string? TakeNotice()
    {
        var notice = _notice;
        _notice = null;
        return notice;
    }

    /// <summary>
    /// One tick. Returns the lines to send now: <c>L</c> when it changes, or as null at a show start
    /// that leaves it unknown, the end
    /// line when the show ends (followed by <c>L</c> as null unless the length came from the start
    /// argument), and the state line when it changed or <paramref name="periodic"/>
    /// is true (once per second). Every periodic tick sends at least one line, so the timer only
    /// shows its disconnected symbol when the cable or the program is gone (keepalive): without a
    /// show, or before the timer's first status, that line is the neutral state.
    /// </summary>
    /// <param name="show">The running show, or null when no show of the locked presentation runs.</param>
    /// <param name="timer">Last status line from the timer, or null if none arrived yet.</param>
    /// <param name="resetSeen">
    /// A reset arrived since the last tick, even if a tap already started the clock again (#74).
    /// </param>
    public IReadOnlyList<ProtocolLine> Tick(ShowState? show, TimerStatusLine? timer, bool periodic, bool resetSeen = false)
    {
        var lines = new List<ProtocolLine>();

        if (show is null)
        {
            if (_show is not null)
            {
                EndShow();
                lines.Add(new EndedLine());

                // Without --length the deck's L goes with the show, so the timer leaves overtime and counts on neutral
                if (_lengthArgument is null)
                {
                    lines.Add(new LengthLine(null));
                    _sentLength = null;
                    _lengthDue = false;
                }
            }
            else
            {
                // Only a failed L is repeated here; without a show the length is never due otherwise
                if (_lengthDue)
                {
                    AddLength(lines);
                }

                if (periodic)
                {
                    lines.Add(NeutralState);
                }
            }

            return lines;
        }

        // A renamed deck (Save As, first AutoSave) keeps its number and its evaluation (#87)
        if (show.ShowNumber != _show)
        {
            StartShow(show);
        }

        if (_lengthDue)
        {
            AddLength(lines);
        }

        if (timer is null)
        {
            if (periodic)
            {
                lines.Add(_lastState ?? NeutralState);
            }

            return lines;
        }

        CheckFirstStatusAfterReconnect(timer);
        if (_pausedByRestore && !timer.Run && !_timeLost
            && (resetSeen || (timer is { Seconds: 0, Run: false } && _lastT != 0)))
        {
            // The speaker reset the restored time instead of resuming it: the next run starts over
            _evaluator = new Evaluator(_marks!, _tolerance);
        }

        if (_timeLost || (_pausedByRestore && !timer.Run))
        {
            // The timer's t does not belong to this talk's evaluation (time lost), or the clock
            // stands at a restored time the speaker has not resumed yet: neutral, no evaluation
            _lastT = timer.Seconds;
            _lastRun = timer.Run;
            AddNeutral(lines, periodic);
            return lines;
        }

        _pausedByRestore = false;

        // A reset on the timer (long press: t == 0 and stopped) starts the evaluation over, once on
        // arrival at 0, or when the runner latched one that a quick tap already hid. A smaller t
        // alone is no reset: a stale or backlog status must not wipe the talk.
        if (resetSeen || (timer is { Seconds: 0, Run: false } && _lastT != 0))
        {
            _evaluator = new Evaluator(_marks!, _tolerance);
        }

        _lastT = timer.Seconds;
        _lastRun = timer.Run;
        LastEvaluation = _evaluator!.Update(timer.Seconds, show.SlideIndex);
        var state = new StateLine(_scheme.For(LastEvaluation.Color), LastEvaluation.Deviation);
        if (periodic || state != _lastState)
        {
            lines.Add(state);
            _lastState = state;
        }

        return lines;
    }

    /// <summary>
    /// A tick while the show data from PowerPoint is stale (#74): the show and its evaluation stay,
    /// nothing is evaluated, and the timer gets the neutral state once per second, so a colour never
    /// drifts on slide data that may be seconds old. A due <c>L</c> still goes out. The neutral
    /// state also becomes the last state, so a reconnect during the stale time replays neutral.
    /// </summary>
    public IReadOnlyList<ProtocolLine> TickStale(bool periodic)
    {
        var lines = new List<ProtocolLine>();
        if (_show is not null && _lengthDue)
        {
            AddLength(lines);
        }

        if (periodic)
        {
            lines.Add(NeutralState);
            _lastState = NeutralState;
        }

        return lines;
    }

    // The first status after a reconnect during a show (#74). It wins over a reset the runner
    // latched for the same status: after a reconnect that latch only says "first status at 0".
    private void CheckFirstStatusAfterReconnect(TimerStatusLine timer)
    {
        if (!_awaitingFirstStatus)
        {
            return;
        }

        _awaitingFirstStatus = false;
        if (_timeLossArmed && timer is { Seconds: 0, Run: false })
        {
            // A timer without the saved time (power loss on firmware before #74) came back at 0
            _timeLost = true;
            _notice = $"timer came back at 0 after a disconnect at t={_tBeforeDisconnect} s, colours off until the show ends";
        }
        else if (_wasRunningAtDisconnect && timer is { Run: false, Seconds: > 0 })
        {
            // The timer restored its time paused (#74 firmware): wait for the speaker's tap
            _pausedByRestore = true;
            _notice = $"timer came back paused at t={timer.Seconds} s, neutral until the clock runs";
        }

        _timeLossArmed = false;
        _wasRunningAtDisconnect = false;
    }

    // Neutral now if the timer shows something else, and once per second as the keepalive; it
    // also becomes the last state, so a reconnect replays neutral
    private void AddNeutral(List<ProtocolLine> lines, bool periodic)
    {
        if (periodic || _lastState != NeutralState)
        {
            lines.Add(NeutralState);
            _lastState = NeutralState;
        }
    }

    // Counts L as sent; a failed send reports back through SendFailed and makes it due again
    private void AddLength(List<ProtocolLine> lines)
    {
        lines.Add(new LengthLine(_length));
        _sentLength = _length;
        _lengthDue = false;
    }

    private void StartShow(ShowState show)
    {
        _show = show.ShowNumber;
        _marks = MarkSet.Build(show.Slides);
        var settings = _settings();
        _scheme = settings.Colors;
        Length = TalkLength.ResolveWithSource(_lengthArgument, _marks, settings.DefaultLengthSeconds);
        _length = Length.Seconds;

        // An unknown L is sent as null at every show start, so no L of an earlier talk stays on the
        // timer; a known one when it differs from what the timer has. A failed L still pending stays due
        _lengthDue = _lengthDue || _length is null || _length != _sentLength;
        _tolerance = settings.ToleranceFor(_length);
        _evaluator = new Evaluator(_marks, _tolerance);
        _lastT = -1;
        _lastState = null;
        LastEvaluation = null;
        ClearReconnectGuards();
    }

    // The guards belong to one show: a new show or the end of the show starts clean
    private void ClearReconnectGuards()
    {
        _awaitingFirstStatus = false;
        _wasRunningAtDisconnect = false;
        _timeLossArmed = false;
        _timeLost = false;
        _pausedByRestore = false;
    }

    private void EndShow()
    {
        _show = null;
        _marks = null;
        _length = _lengthArgument;
        Length = null;
        _evaluator = null;
        _lastT = -1;
        _lastState = null;
        LastEvaluation = null;
        ClearReconnectGuards();
    }
}
