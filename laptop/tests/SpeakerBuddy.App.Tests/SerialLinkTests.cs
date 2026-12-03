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

    // #74: a timer that stops sending while its port stays open (hung firmware) is closed and reopened
    [Fact]
    public void A_timer_silent_for_3_s_is_closed_and_reopened()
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

        Wait.Until(() => disconnects == 1 && connects == 2, "reconnect after the silence");
        Assert.Contains("timer on COM9 silent for 3 s, reconnecting", _log.Lines);
        Assert.All(_opened, device => Assert.Equal("COM9", device.PortName));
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
        Assert.True(Device(0).Disposed);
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
