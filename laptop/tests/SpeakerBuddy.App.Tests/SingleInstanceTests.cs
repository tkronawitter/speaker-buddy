namespace SpeakerBuddy.App.Tests;

public sealed class SingleInstanceTests
{
    private static readonly TimeSpan NoWait = TimeSpan.Zero;

    // A fresh name per test, so the tests never meet a running tray or each other.
    private readonly string _name = $@"Local\SpeakerBuddy-tests-{Guid.NewGuid():N}";

    [Fact]
    public void The_tray_guard_is_per_logon_session()
    {
        Assert.Equal(@"Local\SpeakerBuddy", SingleInstance.TrayName);
    }

    [Fact]
    public void The_first_start_owns_the_guard()
    {
        using var first = SingleInstance.Acquire(_name);

        Assert.Equal(SingleInstanceState.First, first.State);
        Assert.Null(first.Error);
    }

    // A mutex is re-entrant on its owner thread; another instance is another thread (process)
    [Fact]
    public void A_second_start_finds_the_first_one_running()
    {
        using var first = new GuardThread(_name);

        using var second = SingleInstance.Acquire(_name, NoWait);

        Assert.Equal(SingleInstanceState.AlreadyRunning, second.State);
    }

    [Fact]
    public void A_start_after_the_first_one_ended_owns_the_guard_again()
    {
        new GuardThread(_name).Dispose();

        using var next = SingleInstance.Acquire(_name, NoWait);

        Assert.Equal(SingleInstanceState.First, next.State);
    }

    [Fact]
    public void A_second_start_that_exits_leaves_the_first_one_guarded()
    {
        using var first = new GuardThread(_name);
        new GuardThread(_name, NoWait).Dispose();

        using var third = SingleInstance.Acquire(_name, NoWait);

        Assert.Equal(SingleInstanceState.AlreadyRunning, third.State);
    }

    // #74: "Stop" releases the guard before its teardown; a start in that time waits and runs
    [Fact]
    public void A_start_waits_for_an_instance_that_is_stopping()
    {
        using var first = new GuardThread(_name);
        var releaser = new Thread(() =>
        {
            Thread.Sleep(300);
            first.Release();
        });
        releaser.Start();

        using var next = SingleInstance.Acquire(_name, TimeSpan.FromSeconds(5));
        releaser.Join();

        Assert.Equal(SingleInstanceState.First, next.State);
    }

    // #74: a crashed instance leaves the mutex abandoned; the next start takes it. Join returns
    // before Windows has ended the OS thread and marked the mutex abandoned, so the next start
    // waits like a real one (StopWait) instead of checking once
    [Fact]
    public void A_guard_left_by_a_crashed_instance_is_taken()
    {
        var crashed = new Thread(() => _ = SingleInstance.Acquire(_name));
        crashed.Start();
        crashed.Join();

        using var next = SingleInstance.Acquire(_name, SingleInstance.StopWait);

        Assert.Equal(SingleInstanceState.First, next.State);
    }

    [Fact]
    public void Disposing_twice_is_harmless()
    {
        var first = SingleInstance.Acquire(_name);

        first.Release();
        first.Dispose();
        first.Dispose();
    }

    [Fact]
    public void A_foreign_object_under_the_name_lets_the_program_run_unguarded()
    {
        using var foreign = new EventWaitHandle(false, EventResetMode.ManualReset, _name);

        using var guard = SingleInstance.Acquire(_name);

        Assert.Equal(SingleInstanceState.GuardFailed, guard.State);
        Assert.Contains(nameof(WaitHandleCannotBeOpenedException), guard.Error, StringComparison.Ordinal);
    }

    // Another instance: acquires the guard on a thread of its own and holds it until released;
    // the mutex is released on the thread that owns it
    private sealed class GuardThread : IDisposable
    {
        private readonly ManualResetEventSlim _acquired = new();
        private readonly ManualResetEventSlim _release = new();
        private readonly Thread _thread;

        public GuardThread(string name, TimeSpan? wait = null)
        {
            _thread = new Thread(() =>
            {
                using var guard = SingleInstance.Acquire(name, wait);
                State = guard.State;
                _acquired.Set();
                _release.Wait();
            });
            _thread.Start();
            _acquired.Wait();
        }

        public SingleInstanceState State { get; private set; }

        public void Release()
        {
            _release.Set();
            _thread.Join();
        }

        public void Dispose()
        {
            Release();
            _acquired.Dispose();
            _release.Dispose();
        }
    }
}
