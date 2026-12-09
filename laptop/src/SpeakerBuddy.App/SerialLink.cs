using System.Diagnostics;
using System.Runtime.Versioning;
using SpeakerBuddy.Core;

namespace SpeakerBuddy.App;

/// <summary>The connection to the timer as <see cref="TalkRunner"/> uses it; the tests fake it.</summary>
internal interface ITimerLink : IDisposable
{
    event Action<string>? Connected;

    event Action? Disconnected;

    event Action<TimerStatusLine>? StatusReceived;

    event Action<FirmwareLine>? FirmwareReceived;

    /// <summary>True while a close given up after its timeout still holds the port in the driver.</summary>
    bool ReleasePending { get; }

    void Start();

    bool Send(ProtocolLine line);
}

/// <summary>
/// Serial connection to the timer (requirements L-06, A-03): finds the port, opens it with DTR and
/// RTS off so the board does not reset, reads status lines, writes laptop lines, and reconnects
/// after the cable was pulled. Events are raised on the link's background thread.
/// A port counts as the timer only once it sent a valid timer line (status or firmware) within
/// <see cref="IdentifyTimeout"/> of the open; until then nothing is written to it, and a silent
/// port is closed and the next candidate tried, so another ESP32-S3 board with the same USB
/// identity is never taken for the timer. A connected timer that sends no valid line for
/// <see cref="SilenceTimeout"/> (it sends one at least every second) counts as disconnected, so a
/// hung board is noticed even while the port stays open (#74); the port itself stays open, and the
/// next valid line on it connects the timer again. A board reset by its watchdog keeps its USB
/// port, and closing a port whose device stalled hung for 30 s on the bench (L8). Only a failing
/// read closes the port, and a close that hangs is given up after <see cref="CloseTimeout"/>.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SerialLink : ITimerLink
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(2);

    /// <summary>How long after the open the first valid timer line may take.</summary>
    internal static readonly TimeSpan IdentifyTimeout = TimeSpan.FromSeconds(3);

    /// <summary>How long a connected timer may stay without a valid line.</summary>
    internal static readonly TimeSpan SilenceTimeout = TimeSpan.FromSeconds(3);

    /// <summary>How long a close may hang in the driver before the link gives it up and goes on.</summary>
    internal static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long a silent timer is waited for on its open port before the port is closed and opened
    /// again: the safety net for a handle that neither delivers nor fails (sleep and resume, a
    /// re-enumeration Windows did not report as an error).
    /// </summary>
    internal static readonly TimeSpan KeptPortTimeout = TimeSpan.FromSeconds(30);

    private readonly Func<IReadOnlyList<string>> _findPorts;
    private readonly Func<string, ISerialDevice> _open;
    private readonly Action<string> _log;
    private readonly Func<TimeSpan> _now;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _portLock = new();
    private ISerialDevice? _port;
    private string? _portName;
    private volatile bool _identified;
    private Task? _loop;
    private int _disposed;

    // Closes given up after CloseTimeout whose worker has not returned yet
    private int _closesPending;

    // Link thread only: the ports whose failed open was already logged, until one opens again
    private readonly HashSet<string> _openFailureLogged = [];

    // Link thread only: which candidate to open next, and the candidate list last logged
    private int _candidate;
    private string? _loggedCandidates;

    /// <param name="findPorts">Returns the candidate ports in the order to try, empty while no timer is attached.</param>
    /// <param name="log">Receives failures the link recovered from; the link never throws them on.</param>
    public SerialLink(Func<IReadOnlyList<string>> findPorts, Action<string> log)
        : this(findPorts, WindowsSerialDevice.Open, log)
    {
    }

    /// <param name="open">Opens the named port, or throws as <see cref="WindowsSerialDevice.Open"/> does.</param>
    /// <param name="clock">Monotonic time for the identify and silence timeouts; null uses a stopwatch.</param>
    internal SerialLink(Func<IReadOnlyList<string>> findPorts, Func<string, ISerialDevice> open, Action<string> log,
                        Func<TimeSpan>? clock = null)
    {
        _findPorts = findPorts ?? throw new ArgumentNullException(nameof(findPorts));
        _open = open ?? throw new ArgumentNullException(nameof(open));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        var stopwatch = Stopwatch.StartNew();
        _now = clock ?? (() => stopwatch.Elapsed);
    }

    /// <summary>
    /// Raised with the port name once the opened port sent its first valid timer line, and again on
    /// the first valid line after the timer was silent on the same open port.
    /// </summary>
    public event Action<string>? Connected;

    /// <summary>
    /// Raised once when a connected timer is lost: its port failed or was closed, or it sent no valid
    /// line for <see cref="SilenceTimeout"/> while the port stays open.
    /// </summary>
    public event Action? Disconnected;

    public bool ReleasePending => Volatile.Read(ref _closesPending) > 0;

    /// <summary>Raised for every valid status line from the timer.</summary>
    public event Action<TimerStatusLine>? StatusReceived;

    /// <summary>Raised for every valid firmware version line from the timer.</summary>
    public event Action<FirmwareLine>? FirmwareReceived;

    public void Start()
    {
        if (_loop is not null)
        {
            throw new InvalidOperationException("The link is already started.");
        }

        // The loop blocks in reads for the whole talk: on a thread of its own, not a pool thread
        // that the pool would have to replace (#76)
        _loop = Task.Factory.StartNew(() => Run(_stop.Token), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>
    /// Sends one line; returns false while no timer is connected (also while an opened port has not
    /// shown yet that it is the timer) or the write failed.
    /// </summary>
    public bool Send(ProtocolLine line)
    {
        var text = Protocol.Serialize(line) + "\n";
        lock (_portLock)
        {
            if (!_identified || _port is not { IsOpen: true })
            {
                return false;
            }

            try
            {
                _port.Write(text);
                return true;
            }
            catch (Exception e) when (e is IOException or InvalidOperationException or TimeoutException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>Stops the loop and closes the port. Safe to call more than once.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stop.Cancel();
        ClosePort();
        var ended = true;
        try
        {
            ended = _loop?.Wait(StopTimeout) ?? true;
        }
        catch (AggregateException e)
        {
            // Stopping is the expected end of the loop; anything else is logged, never thrown at
            // the kill switch
            foreach (var inner in e.InnerExceptions.Where(i => i is not OperationCanceledException))
            {
                _log($"serial loop ended with {inner.GetType().Name} {inner.Message}");
            }
        }

        // A loop still inside an open or a read waits on the token; leave the token source to the
        // finalizer rather than dispose it under the running loop
        if (ended)
        {
            _stop.Dispose();
        }
    }

    private void Run(CancellationToken stop)
    {
        var framer = new LineFramer();
        var buffer = new byte[256];

        while (!stop.IsCancellationRequested)
        {
            try
            {
                ConnectAndRead(framer, buffer, stop);
            }
            catch (Exception e)
            {
                // Only the stop ends the loop: a failed search, open or close is logged and retried
                _log($"serial loop failed, retrying: {e.GetType().Name} {e.Message}");
            }

            stop.WaitHandle.WaitOne(RetryInterval);
        }
    }

    private void ConnectAndRead(LineFramer framer, byte[] buffer, CancellationToken stop)
    {
        var ports = _findPorts();
        if (ports.Count == 0)
        {
            return;
        }

        if (ports.Count > 1)
        {
            var list = string.Join(", ", ports);
            if (list != _loggedCandidates)
            {
                _loggedCandidates = list;
                _log($"{ports.Count} possible timers on {list}, trying them in turn");
            }
        }

        var portName = ports[_candidate % ports.Count];
        if (!TryOpen(portName))
        {
            _candidate++;
            return;
        }

        framer.Reset();
        try
        {
            if (ReadUntilLost(portName, framer, buffer, stop) == ReadEnd.NotATimer)
            {
                _log($"{portName} sent no timer line within {(int)IdentifyTimeout.TotalSeconds} s, not used");
                _candidate++;
            }
        }
        finally
        {
            // Disconnected goes out before the close: Send already sees no timer, and a close that
            // hangs must not delay the neutral state (L8)
            var wasConnected = _identified;
            _identified = false;
            if (wasConnected)
            {
                Raise(nameof(Disconnected), () => Disconnected?.Invoke());
            }

            ClosePort();
        }
    }

    private enum ReadEnd
    {
        Lost,
        NotATimer,
    }

    // A failing subscriber must not take the connection down with it
    private void Raise(string name, Action raise)
    {
        try
        {
            raise();
        }
        catch (Exception e)
        {
            _log($"{name} handler failed: {e.GetType().Name} {e.Message}");
        }
    }

    private bool TryOpen(string portName)
    {
        ISerialDevice port;
        try
        {
            port = _open(portName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            // Once per port until it opens again: a port still held (by a close in the driver or
            // another program) is retried every second and must not flood the log
            if (_openFailureLogged.Add(portName))
            {
                _log($"opening {portName} failed, retrying: {e.GetType().Name} {e.Message}");
            }

            return false;
        }

        _openFailureLogged.Remove(portName);
        lock (_portLock)
        {
            _port = port;
            _portName = portName;
        }

        return true;
    }

    // Reads until the port is lost or the opened port turns out not to be the timer. The first valid
    // timer line raises Connected before it is dispatched. A timer that goes silent raises
    // Disconnected and stays on the open port: its next valid line raises Connected again (#74, L8).
    // A port kept that way counts as lost after KeptPortTimeout, or as soon as the port search no
    // longer lists it.
    private ReadEnd ReadUntilLost(string portName, LineFramer framer, byte[] buffer, CancellationToken stop)
    {
        var lastValid = _now();

        // Once this port sent a timer line it stays the timer's port until a read fails
        var timerPort = false;
        while (!stop.IsCancellationRequested)
        {
            ISerialDevice? port;
            lock (_portLock)
            {
                port = _port;
            }

            if (port is not { IsOpen: true })
            {
                return ReadEnd.Lost;
            }

            var count = 0;
            try
            {
                count = port.Read(buffer, 0, buffer.Length);
            }
            catch (TimeoutException)
            {
                // Nothing arrived in time: only the timeouts below are checked
            }
            catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException)
            {
                return ReadEnd.Lost;
            }

            foreach (var line in framer.Feed(buffer.AsSpan(0, count)))
            {
                if (Dispatch(portName, line))
                {
                    lastValid = _now();
                    timerPort = true;
                }
            }

            // Judge the silence only once the read buffer is drained: a full buffer means more
            // bytes are waiting, and a backlog of lines must not count as silence. A port that
            // floods without a valid line defers the judgement by one timeout at most
            var quiet = _now() - lastValid;
            if (count == buffer.Length && quiet < IdentifyTimeout + SilenceTimeout)
            {
                continue;
            }

            if (!timerPort && quiet >= IdentifyTimeout)
            {
                return ReadEnd.NotATimer;
            }

            if (_identified && quiet >= SilenceTimeout)
            {
                // Send sees no timer from here on; the next valid line identifies it again. Bytes
                // still queued for the board and a half line from before the silence are dropped,
                // so the lines replayed after the board comes back do not land behind a fragment
                _log($"timer on {portName} silent for {(int)SilenceTimeout.TotalSeconds} s, waiting for it on the open port");
                _identified = false;
                DiscardOutput(portName);
                framer.Reset();
                Raise(nameof(Disconnected), () => Disconnected?.Invoke());
                continue;
            }

            if (timerPort && !_identified)
            {
                if (quiet >= KeptPortTimeout)
                {
                    _log($"timer on {portName} silent for {(int)KeptPortTimeout.TotalSeconds} s, opening the port again");
                    return ReadEnd.Lost;
                }

                if (!IsStillListed(portName))
                {
                    _log($"{portName} is no longer listed, opening the timer's port again");
                    return ReadEnd.Lost;
                }
            }
        }

        return ReadEnd.Lost;
    }

    // Drops what is still queued for the board; under the port lock, so no Send writes half a line
    // into the purge. A failure only means nothing could be dropped.
    private void DiscardOutput(string portName)
    {
        lock (_portLock)
        {
            try
            {
                _port?.DiscardOutBuffer();
            }
            catch (Exception e) when (IsPortGone(e) || e is TimeoutException)
            {
                _log($"dropping the output queued for {portName} failed: {e.GetType().Name} {e.Message}");
            }
        }
    }

    // A failing search counts as "still listed": only a search that ran and lacks the port says it is gone
    private bool IsStillListed(string portName)
    {
        try
        {
            return _findPorts().Contains(portName, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e)
        {
            _log($"port search failed while the timer is silent: {e.GetType().Name} {e.Message}");
            return true;
        }
    }

    // One received line; returns true for a valid timer line. A line that fails in any way is
    // logged and dropped, so it can never close the port and start a reconnect loop
    private bool Dispatch(string portName, string line)
    {
        try
        {
            if (!Protocol.TryParse(line, out var parsed))
            {
                return false;
            }

            if (!_identified)
            {
                _identified = true;
                Raise(nameof(Connected), () => Connected?.Invoke(portName));
            }

            if (parsed is TimerStatusLine status)
            {
                Raise(nameof(StatusReceived), () => StatusReceived?.Invoke(status));
            }
            else if (parsed is FirmwareLine firmware)
            {
                Raise(nameof(FirmwareReceived), () => FirmwareReceived?.Invoke(firmware));
            }

            return true;
        }
        catch (Exception e)
        {
            _log($"received line dropped: {e.GetType().Name} {e.Message}");
            return false;
        }
    }

    // The port is taken out under the lock and closed outside it: closing a port whose driver hangs
    // can take seconds, and a Send on the talk thread must not wait for it (#74). Send sees no port
    // from the moment it is taken out. The close runs on a worker and is given up after
    // CloseTimeout, so neither the link thread nor the kill switch waits for a stalled driver (L8);
    // until the driver lets go, a reopen of the same port fails and is retried.
    private void ClosePort()
    {
        ISerialDevice? port;
        string? portName;
        lock (_portLock)
        {
            port = _port;
            portName = _portName;
            _port = null;
            _portName = null;
        }

        if (port is null)
        {
            return;
        }

        // Counted as pending up front and released by the worker, so ReleasePending is never false
        // while an abandoned close still holds the port
        Interlocked.Increment(ref _closesPending);
        var closing = Task.Run(() =>
        {
            try
            {
                Close(port, portName);
            }
            finally
            {
                Interlocked.Decrement(ref _closesPending);
            }
        });
        if (!closing.Wait(CloseTimeout))
        {
            _log($"closing {portName} hangs, abandoned after {(int)CloseTimeout.TotalSeconds} s");
        }
    }

    // Runs on the close worker. Catches everything the close can throw, so an abandoned close
    // leaves no unobserved task exception
    private void Close(ISerialDevice port, string? portName)
    {
        try
        {
            port.Close();
        }
        catch (Exception e) when (IsPortGone(e))
        {
            // The device is already gone; nothing left to close.
        }
        catch (Exception e)
        {
            _log($"closing {portName} failed: {e.GetType().Name} {e.Message}");
        }
        finally
        {
            try
            {
                port.Dispose();
            }
            catch (Exception e) when (IsPortGone(e))
            {
                // Same: a pulled cable can fail the dispose as well.
            }
            catch (Exception e)
            {
                _log($"releasing {portName} failed: {e.GetType().Name} {e.Message}");
            }
        }
    }

    private static bool IsPortGone(Exception e) =>
        e is IOException or UnauthorizedAccessException or InvalidOperationException;
}
