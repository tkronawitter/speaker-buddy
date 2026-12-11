namespace SpeakerBuddy.App.Tests;

// #52: the named event the installer sets to stop the tray
public sealed class StopSignalTests
{
    private readonly List<string> _log = [];

    // A name of its own per test, so parallel runs and a real tray never share one
    private static string UniqueName() => @"Local\SpeakerBuddy-Stop-test-" + Guid.NewGuid().ToString("N");

    [Fact]
    public void The_signal_starts_unset_and_another_process_can_set_it_by_name()
    {
        var name = UniqueName();
        using var signal = StopSignal.Create(name, _log.Add);

        Assert.NotNull(signal);
        Assert.False(signal.WaitOne(0));

        // What the installer does: open the existing event by its name and set it
        Assert.True(EventWaitHandle.TryOpenExisting(name, out var opened));
        using (opened)
        {
            opened.Set();
        }

        Assert.True(signal.WaitOne(0));
        Assert.Empty(_log);
    }

    [Fact]
    public void A_request_made_before_the_start_does_not_stop_the_new_instance()
    {
        var name = UniqueName();
        using var earlier = new EventWaitHandle(true, EventResetMode.ManualReset, name);

        using var signal = StopSignal.Create(name, _log.Add);

        Assert.NotNull(signal);
        Assert.False(signal.WaitOne(0));
    }

    [Fact]
    public void A_name_taken_by_another_kind_of_object_leaves_the_tray_without_the_signal()
    {
        var name = UniqueName();
        using var squatter = new Mutex(false, name);

        var signal = StopSignal.Create(name, _log.Add);

        Assert.Null(signal);
        Assert.Single(_log);
        Assert.StartsWith("stop signal not available, the installer cannot stop the program gently: ", _log[0], StringComparison.Ordinal);
    }
}
