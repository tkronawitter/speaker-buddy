namespace SpeakerBuddy.App;

/// <summary>
/// Single-instance guard of the tray mode (#66): a named mutex per logon session. The first tray
/// instance creates and owns it; a second start finds it and exits. The handle lives as long as this
/// object, so it is kept in a local over the message loop and disposed on the thread that created it.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    /// <summary><c>Local\</c>: one tray per logon session, so a second user or RDP session gets its own.</summary>
    public const string TrayName = @"Local\SpeakerBuddy";

    private Mutex? _mutex;

    private SingleInstance(Mutex? mutex, SingleInstanceState state, string? error)
    {
        _mutex = mutex;
        State = state;
        Error = error;
    }

    public SingleInstanceState State { get; }

    /// <summary>Why the guard could not be taken, when <see cref="State"/> is <see cref="SingleInstanceState.GuardFailed"/>.</summary>
    public string? Error { get; }

    /// <summary>How long a start waits for an instance that is stopping (its Stop can take about 4 s).</summary>
    public static readonly TimeSpan StopWait = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Tries to become the one instance under <paramref name="name"/>, waiting up to
    /// <paramref name="wait"/> (default <see cref="StopWait"/>) for an instance that holds it, so a
    /// restart right after "Stop" runs (#74). Never throws: a mutex that belongs to another user or
    /// elevation level counts as a running instance, a mutex left by a crashed instance (abandoned)
    /// counts as acquired, any other failure (a foreign object under the name) lets the program run
    /// unguarded, because a guard fault must not stop the talk.
    /// </summary>
    public static SingleInstance Acquire(string name, TimeSpan? wait = null)
    {
        Mutex? mutex = null;
        try
        {
            mutex = new Mutex(initiallyOwned: true, name, out var createdNew);
            if (createdNew || WaitForOwner(mutex, wait ?? StopWait))
            {
                return new SingleInstance(mutex, SingleInstanceState.First, null);
            }

            mutex.Dispose();
            return new SingleInstance(null, SingleInstanceState.AlreadyRunning, null);
        }
        catch (UnauthorizedAccessException)
        {
            mutex?.Dispose();
            return new SingleInstance(null, SingleInstanceState.AlreadyRunning, null);
        }
        catch (Exception e) when (e is IOException or WaitHandleCannotBeOpenedException)
        {
            mutex?.Dispose();
            return new SingleInstance(null, SingleInstanceState.GuardFailed, $"{e.GetType().Name} {e.Message}");
        }
    }

    // True once this thread owns the mutex: released in time, or abandoned by a crashed owner
    private static bool WaitForOwner(Mutex mutex, TimeSpan wait)
    {
        try
        {
            return mutex.WaitOne(wait);
        }
        catch (AbandonedMutexException)
        {
            return true;
        }
    }

    public void Dispose() => Release();

    /// <summary>
    /// Gives the guard up now, so a new start can take it while this instance is still stopping.
    /// Must run on the thread that acquired it; safe to call more than once.
    /// </summary>
    public void Release()
    {
        if (_mutex is null)
        {
            return;
        }

        // Owned since creation; releasing before closing keeps it from being left abandoned.
        var mutex = _mutex;
        _mutex = null;
        try
        {
            mutex.ReleaseMutex();
        }
        finally
        {
            mutex.Dispose();
        }
    }
}

internal enum SingleInstanceState
{
    /// <summary>This process owns the guard and runs.</summary>
    First,

    /// <summary>Another instance owns the guard: log it and exit.</summary>
    AlreadyRunning,

    /// <summary>The guard could not be taken; the program runs without it.</summary>
    GuardFailed,
}
