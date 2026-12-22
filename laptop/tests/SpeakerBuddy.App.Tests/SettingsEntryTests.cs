using System.Collections.Concurrent;
using SpeakerBuddy.Core;

namespace SpeakerBuddy.App.Tests;

public sealed class SettingsEntryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"speaker-buddy-tests-{Guid.NewGuid():N}");
    private readonly MemoryLog _log = new();
    private readonly ConcurrentQueue<string> _opened = new();
    private SettingsSnapshot _current;

    public SettingsEntryTests() => _current = SettingsSnapshot.Defaults(Path.Combine(_folder, "R&D", "settings.ini"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private SettingsEntry Entry(Action<string>? openFile = null) => new(() => _current, openFile ?? _opened.Enqueue, _log.Write);

    private static void Click(SettingsEntry entry)
    {
        entry.Open();
        Wait.Until(() => !entry.Opening, "the click to be served");
    }

    [Fact]
    public void The_text_shows_the_state_of_the_file()
    {
        var entry = Entry();
        var problem = new SettingsProblem(7, "wrong");

        Assert.Equal("Open settings", entry.Text);
        _current = _current with { Problems = [problem] };
        Assert.Equal("Open settings (line 7 not used)", entry.Text);
        _current = _current with { Problems = [problem, problem, problem] };
        Assert.Equal("Open settings (3 lines not used)", entry.Text);
        _current = _current with { Unreadable = "in use" };
        Assert.Equal("Open settings (file cannot be read)", entry.Text);
    }

    [Fact]
    public void The_first_click_creates_the_file_and_no_click_overwrites_it()
    {
        var entry = Entry();

        Click(entry);
        Assert.Equal(SettingsText.Template.ReplaceLineEndings("\r\n"), File.ReadAllText(_current.Path));

        File.WriteAllText(_current.Path, "tolerance = 1:00");
        Click(entry);
        Assert.Equal("tolerance = 1:00", File.ReadAllText(_current.Path));

        Assert.Equal([_current.Path, _current.Path], _opened);
        Assert.Equal(["settings opened from the tray", "settings opened from the tray"], _log.Lines);
    }

    // Also when the file appears between the look and the creation
    [Fact]
    public void Creating_never_replaces_a_file()
    {
        SettingsFile.Create(_current.Path);
        File.WriteAllText(_current.Path, "mine");

        Assert.Throws<IOException>(() => SettingsFile.Create(_current.Path));
        Assert.Equal("mine", File.ReadAllText(_current.Path));
    }

    [Fact]
    public void Without_a_program_for_the_file_its_folder_opens()
    {
        var entry = Entry(path =>
        {
            _opened.Enqueue(path);
            if (path == _current.Path)
            {
                throw new System.ComponentModel.Win32Exception(1155, "no program");
            }
        });

        Click(entry);

        Assert.Equal([_current.Path, Path.GetDirectoryName(_current.Path)!], _opened);
        Assert.Equal("Open settings", entry.Text);
        Assert.Contains("opening the settings failed: no program", _log.Lines);
    }

    [Fact]
    public void Without_file_and_folder_the_entry_names_the_folder_until_it_works_again()
    {
        var broken = true;
        var entry = Entry(_ =>
        {
            if (broken)
            {
                throw new InvalidOperationException("no shell");
            }
        });

        Click(entry);
        Assert.Equal($"Settings could not be opened: see {Path.Combine(_folder, "R&&D")}", entry.Text);

        broken = false;
        Click(entry);
        Assert.Equal("Open settings", entry.Text);
    }

    [Fact]
    public void A_click_that_hangs_returns_at_once_and_blocks_further_clicks()
    {
        using var release = new ManualResetEventSlim();
        var entry = Entry(path =>
        {
            _opened.Enqueue(path);
            release.Wait();
        });

        entry.Open();
        entry.Open();
        Wait.Until(() => !_opened.IsEmpty, "the file to be opened");
        entry.Open();
        Assert.True(entry.Opening);

        release.Set();
        Wait.Until(() => !entry.Opening, "the click to be served");
        Assert.Single(_opened);
    }

    [Fact]
    public void The_tray_has_the_entry_below_the_log_and_updates_it_with_the_status()
    {
        Sta.Run(() =>
        {
            using var runner = new TalkRunner(600, _log.Write, poll: () => new PollResult(true, null), link: new FakeTimerLink());
            using var tray = new TrayContext(runner, _log.Write, () => Path.Combine(_folder, "today.log"),
                _ => Assert.Fail("the log was opened"), settings: Entry());
            var items = tray.NotifyIcon.ContextMenuStrip!.Items;
            var log = items.Cast<ToolStripItem>().ToList().FindIndex(item => item.Text == "Open log");
            var entry = items[log + 1];
            Assert.Equal("Open settings", entry.Text);

            _current = _current with { Problems = [new SettingsProblem(7, "wrong")] };
            tray.ShowStatus();
            Assert.Equal("Open settings (line 7 not used)", entry.Text);

            entry.PerformClick();
            Wait.Until(() => !_opened.IsEmpty, "the settings file");
            Assert.True(File.Exists(_current.Path));
        });
    }
}
