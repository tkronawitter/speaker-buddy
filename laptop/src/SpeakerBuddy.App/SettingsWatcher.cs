using System.Diagnostics;
using SpeakerBuddy.Core;

namespace SpeakerBuddy.App;

/// <summary>
/// Follows the settings file (#11) on a thread of its own and publishes what it says as one
/// <see cref="SettingsSnapshot"/>. Tray and talk only read <see cref="Current"/>, so a folder that
/// does not answer holds up this thread and nothing else. One thread also means one file operation at
/// a time.
/// </summary>
internal sealed class SettingsWatcher : IDisposable
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(1);

    // Until the first result, which the program start waits for
    private static readonly TimeSpan FirstCheckInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>A file that cannot be read is reported after this time; editors and scanners lock it briefly.</summary>
    internal static readonly TimeSpan ReportFailureAfter = TimeSpan.FromSeconds(5);

    /// <summary>Checks in a row without the file until it counts as deleted; some editors replace it while saving.</summary>
    private const int MissingChecks = 2;

    private readonly string _path;
    private readonly Action<string> _log;
    private readonly Func<FileStamp?> _stamp;
    private readonly Func<byte[]> _read;
    private readonly CancellationTokenSource _stop = new();
    private readonly ManualResetEventSlim _firstResult = new();
    private volatile SettingsSnapshot _current;

    // Worker thread only: the stamp of the content in use (null reads again at the next check), the
    // stamp at the check before, how often in a row the file was missing, since when it cannot be read, and whether the settings in
    // use come from the file
    private FileStamp? _loaded;
    private FileStamp? _previous;
    private int _missing;
    private TimeSpan? _failingSince;
    private bool _fromFile;

    /// <param name="stamp">Size and time of the file, null if there is none; null asks the file system.</param>
    /// <param name="read">The content of the file; null reads it.</param>
    public SettingsWatcher(string path, Action<string> log, Func<FileStamp?>? stamp = null, Func<byte[]>? read = null)
    {
        _path = path;
        _log = log;
        _stamp = stamp ?? (() => SettingsFile.Stamp(path));
        _read = read ?? (() => SettingsFile.Read(path));
        _current = SettingsSnapshot.Defaults(path);
    }

    /// <summary>The last good settings; never waits.</summary>
    public SettingsSnapshot Current => _current;

    public void Start() => new Thread(Run) { IsBackground = true, Name = "settings" }.Start();

    /// <summary>
    /// Waits until the file was loaded or found missing; false if that took longer than
    /// <paramref name="timeout"/>, also because the file cannot be read.
    /// </summary>
    public bool WaitForFirstResult(TimeSpan timeout) => _firstResult.Wait(timeout);

    /// <summary>
    /// The pause until the next check: short until the first result, but not for ever if a file cannot
    /// be read.
    /// </summary>
    internal TimeSpan NextCheck => Starting ? FirstCheckInterval : CheckInterval;

    // Until the first result, or until the file was reported as unreadable
    private bool Starting => !_firstResult.IsSet && _current.Unreadable is null;

    /// <summary>
    /// Ends the thread without waiting for it: it may hang in the file system, and as a background
    /// thread it dies with the process. It still uses both events, so they are left to the finalizer.
    /// </summary>
    public void Dispose() => _stop.Cancel();

    private void Run()
    {
        var clock = Stopwatch.StartNew();
        while (!_stop.IsCancellationRequested)
        {
            Check(clock.Elapsed);
            _stop.Token.WaitHandle.WaitOne(NextCheck);
        }
    }

    /// <summary>One look at the file by the worker thread; the tests call it directly.</summary>
    /// <param name="now">Monotonic time.</param>
    internal void Check(TimeSpan now)
    {
        try
        {
            if (_stamp() is not { } stamp)
            {
                _previous = null;
                Missing();
                return;
            }

            _missing = 0;
            var stoodStill = stamp == _previous;
            _previous = stamp;

            // A changed file may be saved in steps, first emptied and then written: it counts once it
            // stood still for a check. Only the first result at the start does not wait, a show may be running
            if (stamp == _loaded || (!stoodStill && !Starting))
            {
                return;
            }

            var content = _read();

            // Written while it was read: the content may be half of the old and half of the new
            if (_stamp() == stamp)
            {
                Use(SettingsSnapshot.From(_path, content), SettingsText.Loaded);
                _loaded = stamp;
                _fromFile = true;
            }
        }
        catch (Exception e)
        {
            Failed(now, e);
        }
    }

    private void Missing()
    {
        if (_missing < MissingChecks && ++_missing == MissingChecks)
        {
            Use(SettingsSnapshot.Defaults(_path), _ => SettingsText.NoFile);
            _loaded = null;
            _fromFile = false;
        }
    }

    private void Failed(TimeSpan now, Exception failure)
    {
        _loaded = null;
        _missing = 0;
        _failingSince ??= now;
        var reason = SettingsFile.Reason(failure, _fromFile);
        if (_current.Unreadable != reason && now - _failingSince >= ReportFailureAfter)
        {
            _current = _current with { Unreadable = reason };
            LogReport();
        }
    }

    private void Use(SettingsSnapshot snapshot, Func<TalkSettings, string> summary)
    {
        _failingSince = null;
        _current = snapshot;
        LogReport();
        _log(SettingsText.LogPrefix + summary(snapshot.Settings));
        _firstResult.Set();
    }

    private void LogReport()
    {
        foreach (var line in _current.Report)
        {
            _log(SettingsText.LogPrefix + line);
        }
    }
}
