using System.Diagnostics;
using System.Text;
using SpeakerBuddy.Core;

namespace SpeakerBuddy.App.Tests;

public sealed class SettingsWatcherTests : IDisposable
{
    private const string FilePath = @"C:\data\settings.ini";

    private readonly MemoryLog _log = new();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"speaker-buddy-tests-{Guid.NewGuid():N}");
    private readonly SettingsWatcher _watcher;

    // The file as the watcher sees it: null is no file; a set Error fails the read, as a lock does
    private string? _content;
    private DateTime _written = new(2026, 1, 1, 9, 0, 0, DateTimeKind.Utc);
    private string? _error;
    private Action? _whileReading;
    private int _reads;
    private int _seconds;

    public SettingsWatcherTests()
    {
        Directory.CreateDirectory(_folder);
        _watcher = new SettingsWatcher(FilePath, _log.Write,
            () => _content is null ? null : new FileStamp(_content.Length, _written),
            () =>
            {
                _reads++;
                if (_error is not null)
                {
                    throw new IOException(_error);
                }

                var bytes = Encoding.UTF8.GetBytes(_content!);
                _whileReading?.Invoke();
                return bytes;
            });
    }

    public void Dispose()
    {
        _watcher.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private void Save(string? content)
    {
        _content = content;
        _written = _written.AddSeconds(1);
    }

    private void Check(int times = 1)
    {
        for (var i = 0; i < times; i++)
        {
            _watcher.Check(TimeSpan.FromSeconds(_seconds++));
        }
    }

    private int? Tolerance => _watcher.Current.Settings.ToleranceSeconds;

    [Fact]
    public void The_file_is_read_and_logged_only_when_it_changed()
    {
        Save("tolerance = 1:00");
        Check(5);
        Assert.Equal(60, Tolerance);
        Assert.Equal(1, _reads);
        Assert.Equal(["settings: loaded: tolerance 1:00"], _log.Lines);

        // The same size, only the time differs
        Save("tolerance = 2:00");
        Check(5);
        Assert.Equal(120, Tolerance);
        Assert.Equal(2, _reads);
        Assert.Equal(2, _log.Lines.Count);
    }

    [Fact]
    public void Problems_are_published_and_logged_with_the_settings()
    {
        Save("tolerance = 1:00\nnonsense");
        Check();

        Assert.Equal(2, Assert.Single(_watcher.Current.Problems).Line);
        Assert.Equal(
            ["settings: line 2 not used: expected \"name = value\", such as \"tolerance = 1:00\"", "settings: loaded: tolerance 1:00"],
            _log.Lines);
    }

    [Fact]
    public void A_short_lock_keeps_the_settings_and_is_not_reported()
    {
        Save("tolerance = 1:00");
        Check();
        Save("tolerance = 2:00");
        _error = "in use";
        Check(4);

        Assert.Equal(60, Tolerance);
        Assert.Null(_watcher.Current.Unreadable);
        Assert.Equal(4, _reads);

        _error = null;
        Check();
        Assert.Equal(120, Tolerance);
        Assert.DoesNotContain(_log.Lines, line => line.Contains("cannot be read", StringComparison.Ordinal));
    }

    [Fact]
    public void A_long_lock_is_reported_once_and_the_report_goes_when_the_file_can_be_read()
    {
        Save("tolerance = 1:00");
        Check();
        Save("tolerance = 2:00");
        _error = "in use";
        Check(20);

        const string report = "file cannot be read, the last settings stay. Close other programs that use it and save it again: in use";
        Assert.Equal(60, Tolerance);
        Assert.Equal(report, _watcher.Current.Unreadable);
        Assert.Equal(1, _log.Lines.Count(line => line == $"settings: {report}"));

        // Retried although time and size are the same as at the failed reads
        _error = null;
        Check();
        Assert.Equal(120, Tolerance);
        Assert.Null(_watcher.Current.Unreadable);
    }

    [Fact]
    public void A_file_never_read_reports_that_the_defaults_apply()
    {
        Save("tolerance = 1:00");
        _error = "in use";
        Check(6);

        Assert.Equal(TalkSettings.Default, _watcher.Current.Settings);
        Assert.StartsWith("file cannot be read, the defaults apply. ", _watcher.Current.Unreadable, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_once_is_no_change_and_twice_means_the_defaults()
    {
        Save("tolerance = 1:00");
        Check();

        // Replaced while saving: gone for one look, then the new file
        Save(null);
        Check();
        Assert.Equal(60, Tolerance);
        Save("tolerance = 2:00");
        Check(2);
        Assert.Equal(120, Tolerance);
        Assert.Equal(2, _log.Lines.Count);

        Save(null);
        Check();
        Assert.Equal(120, Tolerance);
        Check(5);
        Assert.Equal(TalkSettings.Default, _watcher.Current.Settings);
        Assert.Equal("settings: defaults apply (no settings file)", _log.Lines[^1]);
        Assert.Equal(3, _log.Lines.Count);
    }

    [Fact]
    public void A_file_that_changes_while_it_is_read_is_read_again()
    {
        Save("tolerance = 1:00");
        Check();
        Save("tolerance = 2:0");
        _whileReading = () =>
        {
            _whileReading = null;
            Save("tolerance = 2:00");
        };

        // Half written: neither used nor reported
        Check(2);
        Assert.Null(_whileReading);
        Assert.Equal(60, Tolerance);
        Assert.Empty(_watcher.Current.Problems);

        Check(2);
        Assert.Equal(120, Tolerance);
    }

    // An editor empties the file, takes its time and then writes: neither the empty nor the half
    // file may reach a show that starts in between
    [Fact]
    public void A_changed_file_is_used_only_after_it_stood_still_for_one_check()
    {
        Save("tolerance = 1:00\ndefault talk length = 45");
        Check();
        Assert.Equal(60, Tolerance);

        foreach (var half in new[] { string.Empty, "tolerance = 2:00", "tolerance = 2:00\ndefault" })
        {
            Save(half);
            Check();
            Assert.Equal(new TalkSettings(60, 2700, ColorScheme.Default), _watcher.Current.Settings);
        }

        Save("tolerance = 2:00\ndefault talk length = 30");
        Check();
        Assert.Equal(60, Tolerance);
        Check();
        Assert.Equal(new TalkSettings(120, 1800, ColorScheme.Default), _watcher.Current.Settings);
        Assert.Equal(2, _reads);
    }

    // Without a first result too, once the start is long over: the save that ends the lock can empty
    // the file first
    [Fact]
    public void After_a_report_the_first_load_waits_for_a_file_that_stood_still()
    {
        Save("tolerance = 1:00");
        _error = "in use";
        Check(6);
        Assert.NotNull(_watcher.Current.Unreadable);

        _error = null;
        Save(string.Empty);
        Check();
        Assert.False(_watcher.WaitForFirstResult(TimeSpan.Zero));
        Assert.NotNull(_watcher.Current.Unreadable);

        Save("tolerance = 2:00");
        Check(2);
        Assert.Equal(120, Tolerance);
        Assert.Equal("settings: loaded: tolerance 2:00", _log.Lines[^1]);
        Assert.DoesNotContain("settings: loaded: defaults", _log.Lines);
    }

    [Fact]
    public void No_file_is_a_result_only_after_the_second_look()
    {
        Check();
        Assert.False(_watcher.WaitForFirstResult(TimeSpan.Zero));

        Check();
        Assert.True(_watcher.WaitForFirstResult(TimeSpan.Zero));
    }

    // A program restarted during a talk: a scanner or editor that holds the file for a moment must
    // not give the running show the defaults
    [Fact]
    public void The_start_waits_for_a_result_and_not_for_a_failed_look()
    {
        var reads = 0;
        using var watcher = new SettingsWatcher(FilePath, _log.Write, () => new FileStamp(1, _written),
            () => Interlocked.Increment(ref reads) <= 4 ? throw new IOException("in use") : Encoding.UTF8.GetBytes("tolerance = 1:00"));

        var clock = Stopwatch.StartNew();
        watcher.Start();
        Assert.True(watcher.WaitForFirstResult(TimeSpan.FromSeconds(10)));

        Assert.Equal(60, watcher.Current.Settings.ToleranceSeconds);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"took {clock.Elapsed}");
    }

    [Fact]
    public void Checks_are_quick_only_until_the_first_result_or_the_report()
    {
        Save("tolerance = 1:00");
        _error = "in use";
        Check();
        Assert.Equal(TimeSpan.FromMilliseconds(100), _watcher.NextCheck);
        Check(5);
        Assert.NotNull(_watcher.Current.Unreadable);
        Assert.Equal(TimeSpan.FromSeconds(1), _watcher.NextCheck);

        _error = null;
        Check();
        Assert.Equal(60, Tolerance);
        Assert.Equal(TimeSpan.FromSeconds(1), _watcher.NextCheck);
    }

    [Fact]
    public void A_file_that_is_too_large_gets_its_own_advice()
    {
        File.WriteAllText(RealFile, "tolerance = 1:00");
        using var watcher = new SettingsWatcher(RealFile, _log.Write);
        watcher.Check(TimeSpan.Zero);
        File.WriteAllBytes(RealFile, new byte[SettingsFile.MaxBytes + 1]);
        for (var second = 1; second <= 8; second++)
        {
            watcher.Check(TimeSpan.FromSeconds(second));
        }

        const string advice = "file cannot be used, the last settings stay: it is larger than 64 KB. "
            + "Delete it and choose \"Open settings\" for a new one";
        Assert.Equal(advice, watcher.Current.Unreadable);
        Assert.Equal(60, watcher.Current.Settings.ToleranceSeconds);
        Assert.Equal(1, _log.Lines.Count(line => line == $"settings: {advice}"));
    }

    [Fact]
    public void A_folder_that_does_not_answer_holds_up_neither_reader_nor_end()
    {
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        using var left = new ManualResetEventSlim();
        var calls = 0;
        var watcher = new SettingsWatcher(FilePath, _log.Write, () =>
        {
            Interlocked.Increment(ref calls);
            entered.Set();
            release.Wait();
            left.Set();
            return null;
        });
        try
        {
            watcher.Start();
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(watcher.WaitForFirstResult(TimeSpan.FromMilliseconds(20)));

            var clock = Stopwatch.StartNew();
            Assert.Equal(TalkSettings.Default, watcher.Current.Settings);
            watcher.Dispose();
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1));
            Assert.Equal(1, Volatile.Read(ref calls));
        }
        finally
        {
            release.Set();

            // The worker leaves the call before the events are disposed
            Assert.True(left.Wait(TimeSpan.FromSeconds(5)));
        }
    }

    // On a real file

    private string RealFile => Path.Combine(_folder, "settings.ini");

    [Fact]
    public void The_first_result_is_there_when_the_wait_ends()
    {
        File.WriteAllText(RealFile, "tolerance = 1:00");
        using var watcher = new SettingsWatcher(RealFile, _log.Write);

        watcher.Start();

        Assert.True(watcher.WaitForFirstResult(TimeSpan.FromSeconds(5)));
        Assert.Equal(60, watcher.Current.Settings.ToleranceSeconds);
    }

    [Fact]
    public void A_file_an_editor_holds_open_is_read_and_a_locked_one_is_not()
    {
        File.WriteAllText(RealFile, "tolerance = 1:00");
        using (new FileStream(RealFile, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            Assert.Equal(60, SettingsFile.Load(RealFile).Settings.ToleranceSeconds);
        }

        using (new FileStream(RealFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.NotNull(SettingsFile.Load(RealFile).Unreadable);
        }
    }

    [Fact]
    public void A_missing_file_or_folder_has_no_stamp()
    {
        Assert.Null(SettingsFile.Stamp(RealFile));
        Assert.Null(SettingsFile.Stamp(Path.Combine(_folder, "missing", "settings.ini")));
        Assert.Equal(TalkSettings.Default, SettingsFile.Load(RealFile).Settings);
        Assert.Null(SettingsFile.Load(RealFile).Unreadable);
    }

    [SymbolicLinkFact]
    public void A_symbolic_link_has_the_stamp_of_its_final_target()
    {
        var target = Path.Combine(_folder, "target.ini");
        var middle = Path.Combine(_folder, "middle.ini");
        File.WriteAllText(target, "tolerance = 1:00");
        File.CreateSymbolicLink(middle, target);
        File.CreateSymbolicLink(RealFile, middle);

        Assert.Equal(SettingsFile.Stamp(target), SettingsFile.Stamp(RealFile));
        File.WriteAllText(target, "tolerance = 1:00 and more");
        Assert.Equal(25, SettingsFile.Stamp(RealFile)?.Length);

        // A link to nothing is no file
        File.Delete(target);
        Assert.Null(SettingsFile.Stamp(RealFile));
    }

    [Fact]
    public void The_size_limit_is_64_kilobytes()
    {
        File.WriteAllBytes(RealFile, new byte[SettingsFile.MaxBytes]);
        Assert.Equal(SettingsFile.MaxBytes, SettingsFile.Read(RealFile).Length);

        File.WriteAllBytes(RealFile, new byte[SettingsFile.MaxBytes + 1]);
        Assert.Throws<InvalidDataException>(() => SettingsFile.Read(RealFile));
    }

    [Fact]
    public void The_file_lies_next_to_the_log_folder()
    {
        Assert.Equal(RealFile, SettingsFile.PathNextTo(new FileLog(Path.Combine(_folder, "logs"), () => DateTime.Now)));
    }
}

/// <summary>
/// A test that needs symbolic links. Windows without developer mode lets only an administrator create
/// them: the test then counts as skipped, not as passed.
/// </summary>
internal sealed class SymbolicLinkFactAttribute : FactAttribute
{
    private static readonly string? Refusal = TryLink();

    public SymbolicLinkFactAttribute() => Skip = Refusal;

    private static string? TryLink()
    {
        var link = Path.Combine(Path.GetTempPath(), $"speaker-buddy-link-{Guid.NewGuid():N}");
        try
        {
            File.CreateSymbolicLink(link, link + ".target");
            File.Delete(link);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"Windows refuses symbolic links here: {e.GetType().Name}";
        }
    }
}
