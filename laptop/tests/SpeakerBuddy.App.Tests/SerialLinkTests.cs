using System.Collections.Concurrent;
using SpeakerBuddy.Core;

namespace SpeakerBuddy.App.Tests;

public class SerialLinkTests
{
    // What a timer sends on its own right after the open; it makes the port count as the timer
    private const string Hello = "{\"v\":1,\"fw\":\"test\"}\n";

    private readonly MemoryLog _log = new();
    private readonly ConcurrentQueue<FakeSerialDevice> _opened = new();
    private long _clockTicks;

    // The link's monotonic clock; it stands still unless a test moves it, so no timeout fires by itself
    private TimeSpan ClockNow
    {
        get => TimeSpan.FromTicks(Interlocked.Read(ref _clockTicks));
        set => Interlocked.Exchange(ref _clockTicks, value.Ticks);
    }

    /// <param name="isTimer">Returns, per port, whether the opened board is a timer that greets with <see cref="Hello"/>.</param>
    private SerialLink Link(Func<IReadOnlyList<string>>? findPorts = null, Func<string, bool>? isTimer = null) =>
        new(findPorts ?? (() => ["COM9"]), name =>
        {
            var device = new FakeSerialDevice(name);
            if (isTimer?.Invoke(name) ?? true)
            {
                device.Receive(Hello);
            }

            _opened.Enqueue(device);
            return device;
        }, _log.Write, () => ClockNow);

    private FakeSerialDevice Device(int index) => _opened.ElementAt(index);

    // #74: another ESP32-S3 board with the timer's USB identity sends no timer line; it is never
    // written to, never reported as connected, and the next candidate is tried
    [Fact]
    public void A_board_that_sends_no_timer_line_is_skipped_for_the_next_candidate()
    {
        using var link = Link(() => ["COM3", "COM4"], name => name == "COM4");
        var connected = new ConcurrentQueue<string>();
        link.Connected += connected.Enqueue;
        link.Start();
        Wait.Until(() => !_opened.IsEmpty, "first open");

        Assert.False(link.Send(new LengthLine(600)));
        ClockNow = TimeSpan.FromSeconds(3.1);

        Wait.Until(() => !connected.IsEmpty, "the timer on the second candidate");
        Assert.Equal(["COM4"], connected);
        Assert.Equal("COM3", Device(0).PortName);
        Assert.Equal(string.Empty, Device(0).Written);
        Assert.True(Device(0).Disposed);
        Assert.Contains("COM3 sent no timer line within 3 s, not used", _log.Lines);
        Assert.Contains("2 possible timers on COM3, COM4, trying them in turn", _log.Lines);
    }

    [Fact]
    public void Garbage_does_not_make_a_port_the_timer()
    {
        using var link = Link(isTimer: _ => false);
        var connects = 0;
        link.Connected += _ => Interlocked.Increment(ref connects);
        link.Start();
        Wait.Until(() => !_opened.IsEmpty, "open");

        Device(0).Receive("I (123) boot: ESP-IDF v6.1\n{\"v\":1,\"L\":600}\nnoise\n");
        ClockNow = TimeSpan.FromSeconds(3.1);

        Wait.Until(() => _log.Lines.Contains("COM9 sent no timer line within 3 s, not used"), "the port given up");
        Assert.Equal(0, connects);
    }

    // A board that floods the port with garbage keeps the read buffer full; it is still given up
    [Fact]
    public void A_board_flooding_garbage_is_still_given_up()
    {
        using var link = Link(isTimer: _ => false);
        var connects = 0;
        link.Connected += _ => Interlocked.Increment(ref connects);
        link.Start();
        Wait.Until(() => !_opened.IsEmpty, "open");

        var flood = Enumerable.Repeat((byte)'x', 256).ToArray();
        for (var i = 0; i < 200; i++)
        {
            Device(0).Receive(flood);
        }

        ClockNow = TimeSpan.FromSeconds(6.1);

        Wait.Until(() => _log.Lines.Contains("COM9 sent no timer line within 3 s, not used"), "the port given up");
        Assert.Equal(0, connects);
    }

    // #74: a timer that stops sending while its port stays open (hung firmware, watchdog reset
    // without a USB re-enumeration) counts as disconnected after 3 s, but its port stays open: the
    // next valid line on the same port connects it again. Closing the port there hung for 30 s on
    // the bench (L8).
    [Fact]
    public void A_timer_silent_for_3_s_keeps_its_port_and_connects_again_on_the_next_line()
    {
        using var link = Link();
        var connects = 0;
        var disconnects = 0;
        link.Connected += _ => Interlocked.Increment(ref connects);
        link.Disconnected += () => Interlocked.Increment(ref disconnects);
        link.Start();
        Wait.Until(() => connects == 1, "first connect");

        ClockNow = TimeSpan.FromSeconds(2.9);
        Thread.Sleep(100);
        Assert.Equal(0, disconnects);

        ClockNow = TimeSpan.FromSeconds(3.1);
        Wait.Until(() => disconnects == 1, "disconnect after the silence");
        Assert.False(link.Send(new LengthLine(600)));
        Assert.Equal(1, Device(0).OutputDiscards);

        // Still silent long after, but below the 30 s safety net: no "not a timer", no close, no
        // second open. A half line from before the silence is dropped with the framer
        ClockNow = TimeSpan.FromSeconds(20);
        Thread.Sleep(200);

        Device(0).Receive("{\"v\":1,\"t\":629,\"run\":true}\n");

        Wait.Until(() => connects == 2, "connected again on the same port");
        Assert.Single(_opened);
        Assert.True(Device(0).IsOpen);
        Assert.False(Device(0).Disposed);
        Assert.Equal(1, disconnects);
        Assert.True(link.Send(new LengthLine(600)));
        Assert.Contains("timer on COM9 silent for 3 s, waiting for it on the open port", _log.Lines);
        Assert.DoesNotContain("COM9 sent no timer line within 3 s, not used", _log.Lines);
    }

    // #74 (L8): a close that hangs in the driver is given up after 2 s, so the retry does not wait
    // for it, and the disconnect goes out before the close starts
    [Fact]
    public void A_hanging_close_is_abandoned_after_2_s()
    {
        using var finish = new ManualResetEventSlim();
        var device = new FakeSerialDevice("COM9", onClose: () => finish.Wait(TimeSpan.FromSeconds(10)));
        device.Receive(Hello);
        var connected = false;
        var disconnects = 0;
        using var link = new SerialLink(() => ["COM9"], _ => device, _log.Write, () => ClockNow);
        link.Connected += _ => connected = true;
        link.Disconnected += () => Interlocked.Increment(ref disconnects);
        link.Start();
        Wait.Until(() => connected, "connected");

        var lost = System.Diagnostics.Stopwatch.StartNew();
        device.Lose();

        Wait.Until(() => disconnects == 1, "disconnect while the close still hangs");
        Assert.True(lost.Elapsed < TimeSpan.FromSeconds(1), $"disconnect took {lost.Elapsed}");
        Wait.Until(() => _log.Lines.Contains("closing COM9 hangs, abandoned after 2 s"), "the close given up");
        Assert.True(link.ReleasePending);
        finish.Set();
        Wait.Until(() => !link.ReleasePending, "the hanging close returned");
    }

    // L8: the kill switch returns even while the close hangs in the driver
    [Fact]
    public void Dispose_returns_while_the_close_hangs()
    {
        using var finish = new ManualResetEventSlim();
        var device = new FakeSerialDevice("COM9", onClose: () => finish.Wait(TimeSpan.FromSeconds(10)));
        device.Receive(Hello);
        var connected = false;
        var link = new SerialLink(() => ["COM9"], _ => device, _log.Write, () => ClockNow);
        link.Connected += _ => connected = true;
        link.Start();
        Wait.Until(() => connected, "connected");

        var watch = System.Diagnostics.Stopwatch.StartNew();
        link.Dispose();
        watch.Stop();
        finish.Set();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(4.5), $"Dispose took {watch.Elapsed}");
        Assert.Contains("closing COM9 hangs, abandoned after 2 s", _log.Lines);
    }

    // L8: a port that fails while the timer is silent on it raises no second Disconnected
    [Fact]
    public void A_silent_timer_whose_port_fails_is_disconnected_once()
    {
        using var link = Link();
        var connects = 0;
        var disconnects = 0;
        link.Connected += _ => Interlocked.Increment(ref connects);
        link.Disconnected += () => Interlocked.Increment(ref disconnects);
        link.Start();
        Wait.Until(() => connects == 1, "first connect");
        ClockNow = TimeSpan.FromSeconds(3.1);
        Wait.Until(() => disconnects == 1, "disconnect after the silence");

        Device(0).Lose();

        Wait.Until(() => _opened.Count == 2, "the port opened again");
        Assert.True(Device(0).Disposed);
        Wait.Until(() => connects == 2, "connected on the new handle");
        Assert.Equal(1, disconnects);
    }

    // L8 safety net: a handle that neither delivers nor fails is closed and opened again after 30 s
    [Fact]
    public void A_kept_port_silent_for_30_s_is_opened_again()
    {
        using var link = Link();
        var connects = 0;
        var disconnects = 0;
        link.Connected += _ => Interlocked.Increment(ref connects);
        link.Disconnected += () => Interlocked.Increment(ref disconnects);
        link.Start();
        Wait.Until(() => connects == 1, "first connect");
        ClockNow = TimeSpan.FromSeconds(3.1);
        Wait.Until(() => disconnects == 1, "disconnect after the silence");

        ClockNow = TimeSpan.FromSeconds(29.9);
        Thread.Sleep(100);
        Assert.Single(_opened);

        ClockNow = TimeSpan.FromSeconds(30.1);

        Wait.Until(() => _opened.Count == 2, "the port opened again");
        Assert.True(Device(0).Disposed);
        Wait.Until(() => connects == 2, "connected on the new handle");
        Assert.Equal(1, disconnects);
        Assert.Contains("timer on COM9 silent for 30 s, opening the port again", _log.Lines);
    }

    // L8 safety net: a kept port the search no longer lists is given up at once
    [Fact]
    public void A_kept_port_no_longer_listed_is_given_up()
    {
        var listed = 1;
        using var link = Link(() => Volatile.Read(ref listed) == 1 ? ["COM9"] : []);
        var connects = 0;
        var disconnects = 0;
        link.Connected += _ => Interlocked.Increment(ref connects);
        link.Disconnected += () => Interlocked.Increment(ref disconnects);
        link.Start();
        Wait.Until(() => connects == 1, "first connect");
        ClockNow = TimeSpan.FromSeconds(3.1);
        Wait.Until(() => disconnects == 1, "disconnect after the silence");

        Volatile.Write(ref listed, 0);

        Wait.Until(() => Device(0).Disposed, "the port closed");
        Assert.Contains("COM9 is no longer listed, opening the timer's port again", _log.Lines);
        Assert.Equal(1, disconnects);
    }

    // L8: a port that cannot be opened (still held by a hanging close) is logged once, not every second
    [Fact]
    public void A_failing_open_is_logged_once_per_port()
    {
        var attempts = 0;
        using var link = new SerialLink(() => ["COM9"], _ =>
        {
            Interlocked.Increment(ref attempts);
            throw new UnauthorizedAccessException("Access to the port 'COM9' is denied.");
        }, _log.Write, () => ClockNow);

        link.Start();

        Wait.Until(() => Volatile.Read(ref attempts) >= 3, "three open attempts");
        Assert.Single(_log.Lines, line => line.StartsWith("opening COM9 failed", StringComparison.Ordinal));
        Assert.Contains("opening COM9 failed, retrying: UnauthorizedAccessException Access to the port 'COM9' is denied.", _log.Lines);
    }

    // The loop blocks in reads for the whole talk, so it must not hold a thread-pool thread (#76)
    [Fact]
    public void The_serial_loop_runs_on_a_thread_of_its_own()
    {
        // 0 until the first open attempt, then 1 on a pool thread or 2 on a thread of its own
        var seen = 0;
        using var link = new SerialLink(() => ["COM9"], _ =>
        {
            Interlocked.CompareExchange(ref seen, Thread.CurrentThread.IsThreadPoolThread ? 1 : 2, 0);
            throw new UnauthorizedAccessException("Access to the port 'COM9' is denied.");
        }, _log.Write, () => ClockNow);

        link.Start();

        Wait.Until(() => Volatile.Read(ref seen) != 0, "an open attempt");
        Assert.Equal(2, seen);
    }

    [Fact]
    public void Connects_to_the_found_port_and_raises_connected()
    {
        using var link = Link();
        string? connected = null;
        link.Connected += port => connected = port;

        link.Start();

        Wait.Until(() => connected is not null, "connected");
        Assert.Equal("COM9", connected);
    }

    [Fact]
    public void Status_and_firmware_lines_are_raised_and_garbage_is_ignored()
    {
        using var link = Link();
        var statuses = new ConcurrentQueue<TimerStatusLine>();
        var firmware = new ConcurrentQueue<FirmwareLine>();
        link.StatusReceived += statuses.Enqueue;
        link.FirmwareReceived += firmware.Enqueue;
        link.Start();
        Wait.Until(() => !_opened.IsEmpty, "open");

        Device(0).Receive("noise\n{\"v\":2,\"t\":1,\"run\":true}\n{\"v\":1,\"t\":42,");
        Device(0).Receive("\"run\":true}\n{\"v\":1,\"fw\":\"v0.1.0-3-gabc1234\"}\n");

        Wait.Until(() => firmware.Count == 2, "firmware line");
        Assert.Equal([new TimerStatusLine(42, true)], statuses);
        Assert.Equal([new FirmwareLine("test"), new FirmwareLine("v0.1.0-3-gabc1234")], firmware);
    }

    // Unknown types, laptop-to-timer types, garbage and invalid UTF-8 (boot or console output on the
    // same port) are dropped line by line; none of them may close the port and start a reconnect (#73)
    [Fact]
    public void Bad_lines_are_dropped_without_a_reconnect()
    {
        using var link = Link();
        var statuses = new ConcurrentQueue<TimerStatusLine>();
        var disconnects = 0;
        link.StatusReceived += statuses.Enqueue;
        link.Disconnected += () => Interlocked.Increment(ref disconnects);
        link.Start();
        Wait.Until(() => !_opened.IsEmpty, "open");

        Device(0).Receive("{\"v\":1,\"x\":1}\n{\"v\":1,\"state\":\"ended\"}\n{\"v\":1,\"L\":600}\n\u0001\u0002}{\n");
        Device(0).Receive([0x7B, 0xC3, 0x28, 0xFF, 0x80, (byte)'\n']);
        Device(0).Receive("{\"v\":1,\"t\":7,\"run\":true}\n");

        Wait.Until(() => !statuses.IsEmpty, "status after the bad lines");
        Assert.Equal([new TimerStatusLine(7, true)], statuses);
        Assert.Equal(0, disconnects);
        Assert.Single(_opened);
    }

    [Fact]
    public void Send_writes_one_serialized_line_and_fails_while_disconnected()
    {
        using var link = Link(() => []);

        Assert.False(link.Send(new LengthLine(600)));

        using var connectedLink = Link();
        var connected = false;
        connectedLink.Connected += _ => connected = true;
        connectedLink.Start();
        Wait.Until(() => connected, "connected");

        Assert.True(connectedLink.Send(new LengthLine(600)));
        Assert.True(connectedLink.Send(new EndedLine()));
        Assert.Equal("{\"v\":1,\"L\":600}\n{\"v\":1,\"state\":\"ended\"}\n", Device(0).Written);
    }

    [Fact]
    public void A_lost_port_raises_disconnected_and_the_link_reconnects()
    {
        using var link = Link();
        var connects = 0;
        var disconnects = 0;
        link.Connected += _ => Interlocked.Increment(ref connects);
        link.Disconnected += () => Interlocked.Increment(ref disconnects);
        link.Start();
        Wait.Until(() => connects == 1, "first connect");

        Device(0).Lose();

        Wait.Until(() => disconnects == 1, "disconnect");

        // Disconnected goes out before the close (L8), so the old handle is released just after it
        Wait.Until(() => Device(0).Disposed, "the lost handle released");
        Wait.Until(() => connects == 2, "reconnect");
        Assert.Equal(2, _opened.Count);
    }

    [Fact]
    public void A_failing_open_is_retried()
    {
        var attempts = 0;
        var device = new FakeSerialDevice();
        device.Receive(Hello);
        using var link = new SerialLink(() => ["COM9"], _ =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
            {
                throw new UnauthorizedAccessException("Access to the port 'COM9' is denied.");
            }

            return device;
        }, _log.Write, () => ClockNow);
        var connected = false;
        link.Connected += _ => connected = true;

        link.Start();

        Wait.Until(() => connected, "connect after the retry");
        Assert.Equal(2, attempts);
    }

    [Fact]
    public void A_throwing_handler_is_logged_and_the_connection_stays()
    {
        using var link = Link();
        var statuses = new ConcurrentQueue<TimerStatusLine>();
        link.Connected += _ => throw new InvalidOperationException("handler bug");
        link.StatusReceived += statuses.Enqueue;
        link.Start();
        Wait.Until(() => !_opened.IsEmpty, "open");

        Device(0).Receive("{\"v\":1,\"t\":3,\"run\":false}\n");

        Wait.Until(() => !statuses.IsEmpty, "status after the failed handler");
        Assert.Contains("Connected handler failed: InvalidOperationException handler bug", _log.Lines);
        Assert.Single(_opened);
    }

    // #74: a port whose close hangs in the driver must not block Send on the talk thread
    [Fact]
    public void A_hanging_close_does_not_block_send()
    {
        using var closing = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        var device = new FakeSerialDevice("COM9", onClose: () =>
        {
            closing.Set();
            finish.Wait(TimeSpan.FromSeconds(10));
        });
        device.Receive(Hello);
        var connected = false;
        var link = new SerialLink(() => ["COM9"], _ => device, _log.Write, () => ClockNow);
        link.Connected += _ => connected = true;
        link.Start();
        Wait.Until(() => connected, "connected");

        device.Lose();
        Assert.True(closing.Wait(TimeSpan.FromSeconds(5)), "close started");

        var sent = true;
        var sender = new Thread(() => sent = link.Send(new EndedLine()));
        sender.Start();
        var returned = sender.Join(TimeSpan.FromSeconds(1));
        finish.Set();
        sender.Join();
        link.Dispose();

        Assert.True(returned, "Send waited for the close");
        Assert.False(sent);
    }

    [Fact]
    public void Dispose_closes_the_port_and_can_run_twice()
    {
        var link = Link();
        var connected = false;
        link.Connected += _ => connected = true;
        link.Start();
        Wait.Until(() => connected, "connected");

        link.Dispose();
        link.Dispose();

        Assert.True(Device(0).Disposed);
        Assert.False(link.Send(new EndedLine()));
    }

    [Fact]
    public void Without_a_port_nothing_is_opened()
    {
        var searches = 0;
        using var link = Link(() =>
        {
            Interlocked.Increment(ref searches);
            return [];
        });

        link.Start();

        Wait.Until(() => searches >= 1, "a port search");
        Assert.Empty(_opened);
    }

    [Fact]
    public void Starting_twice_is_refused()
    {
        using var link = Link(() => []);
        link.Start();

        Assert.Throws<InvalidOperationException>(link.Start);
    }
}
