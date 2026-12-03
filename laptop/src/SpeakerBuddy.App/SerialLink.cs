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
/// <see cref="SilenceTimeout"/> (it sends one at least every second) is closed and reopened, so a
/// hung board is noticed even while the port stays open (#74).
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

    private readonly Func<IReadOnlyList<string>> _findPorts;
    private readonly Func<string, ISerialDevice> _open;
    private readonly Action<string> _log;
    private readonly Func<TimeSpan> _now;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _portLock = new();
    private ISerialDevice? _port;
    private volatile bool _identified;
    private Task? _loop;
    private int _disposed;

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

    /// <summary>Raised with the port name once the opened port sent its first valid timer line.</summary>
    public event Action<string>? Connected;

    /// <summary>Raised after an open port was lost or closed.</summary>
    public event Action? Disconnected;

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

        _loop = Task.Run(() => Run(_stop.Token));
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
            var wasConnected = _identified;
            _identified = false;
            ClosePort();
            if (wasConnected)
            {
                Raise(nameof(Disconnected), () => Disconnected?.Invoke());
            }
        }
    }

    private enum ReadEnd
    {
        Lost,
        NotATimer,
        Silent,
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
            return false;
        }

        lock (_portLock)
        {
            _port = port;
        }

        return true;
    }

    // Reads until the port is lost, the opened port turns out not to be the timer, or the timer
    // goes silent. The first valid timer line raises Connected before it is dispatched.
    private ReadEnd ReadUntilLost(string portName, LineFramer framer, byte[] buffer, CancellationToken stop)
    {
        var lastValid = _now();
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

            if (!_identified && quiet >= IdentifyTimeout)
            {
                return ReadEnd.NotATimer;
            }

            if (_identified && quiet >= SilenceTimeout)
            {
                _log($"timer on {portName} silent for {(int)SilenceTimeout.TotalSeconds} s, reconnecting");
                return ReadEnd.Silent;
            }
        }

        return ReadEnd.Lost;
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
    // from the moment it is taken out.
    private void ClosePort()
    {
        ISerialDevice? port;
        lock (_portLock)
        {
            port = _port;
            _port = null;
        }

        if (port is null)
        {
            return;
        }

        try
        {
            port.Close();
        }
        catch (Exception e) when (IsPortGone(e))
        {
            // The device is already gone; nothing left to close.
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
        }
    }

    private static bool IsPortGone(Exception e) =>
        e is IOException or UnauthorizedAccessException or InvalidOperationException;
}
